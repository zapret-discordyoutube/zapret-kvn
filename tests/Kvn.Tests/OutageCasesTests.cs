using System.Text.Json;
using Kvn.Outage;
using Xunit;
namespace Kvn.Tests;

/// The pure rules of a server outage against `shared/outage-cases.json`, the same file the Android module is held to (`OutageCasesTest`): two implementations, one behaviour.
public class OutageCasesTests
{
    static readonly JsonElement Cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "outage-cases.json"))).RootElement;
    static readonly DateTime Zero = new(2026, 12, 22, 0, 3, 0, DateTimeKind.Utc);
    static DateTime At(JsonElement e) => Zero.AddSeconds(e.GetDouble());

    [Fact]
    public void Every_step_of_every_outage_is_answered_as_written()
    {
        int steps = 0;
        foreach (var c in Cases.GetProperty("watch").EnumerateArray())
        {
            var w = new OutageWatch();
            foreach (var s in c.GetProperty("steps").EnumerateArray())
            {
                steps++; var where = $"{c.GetProperty("name")} at {s.GetProperty("t")}"; var now = At(s.GetProperty("t"));
                if (s.TryGetProperty("request", out var r))
                    Assert.True(s.GetProperty("expect").GetString() == w.OnTunnelRequest(r.GetProperty("answered").GetBoolean(), r.GetProperty("traffic").GetBoolean(), TimeSpan.FromSeconds(r.GetProperty("failing").GetDouble()), TimeSpan.FromSeconds(r.GetProperty("limit").GetDouble()), r.GetProperty("leaving").GetBoolean(), r.GetProperty("held").GetBoolean()).ToString(), where);
                if (s.TryGetProperty("plan", out _)) w.PlanCheck(now);
                if (s.TryGetProperty("due", out var due)) Assert.True(due.GetBoolean() == w.CheckDue(now), where);
                if (s.TryGetProperty("check", out var check)) Assert.True(s.GetProperty("through").GetBoolean() == w.OnCheck(Enum.Parse<ServerCheck>(check.GetString()!), now), where);
                if (s.TryGetProperty("next", out var next)) Assert.True(At(next) == w.NextCheck, where);
                if (s.TryGetProperty("was", out var was)) Assert.True(was.GetBoolean() == w.Reset(), where);
            }
        }
        Assert.True(steps > 25);
    }

    [Fact]
    public void Every_line_is_marked_and_cleared_as_written()
    {
        int checks = 0;
        foreach (var c in Cases.GetProperty("marks").EnumerateArray())
        {
            var m = new LineMarks(); var lines = new HashSet<string>();
            foreach (var s in c.GetProperty("steps").EnumerateArray())
            {
                var now = At(s.GetProperty("t"));
                if (s.TryGetProperty("network", out var net)) m.OnNetwork(net.GetString()!);
                if (s.TryGetProperty("line", out var line)) { lines.Add(line.GetString()!); m.Note(line.GetString()!, Enum.Parse<LineSign>(s.GetProperty("sign").GetString()!), now); }
                if (s.TryGetProperty("works", out _)) m.NetworkWorks(now);
                if (s.TryGetProperty("restart", out _)) { var saved = m.Save(now); var network = m.Network; m = new LineMarks(); m.Load(network, saved); }
                if (s.TryGetProperty("marked", out var marked)) { checks++; Assert.True(marked.EnumerateArray().Select(x => x.GetString()!).SequenceEqual(lines.Where(l => m.Marked(l, now)).Order()), $"{c.GetProperty("name")} at {s.GetProperty("t")}: {string.Join(',', lines.Where(l => m.Marked(l, now)))}"); }
            }
        }
        Assert.True(checks > 20);
    }

    [Fact]
    public void The_same_complaint_is_one_event_and_other_lines_are_not_touched()
    {
        var f = Cases.GetProperty("fold"); Assert.Equal(f.GetProperty("window").GetDouble(), RepeatFold.Window.TotalSeconds); Assert.Equal(f.GetProperty("pass").GetInt32(), RepeatFold.PassPerWindow);
        foreach (var p in f.GetProperty("same").EnumerateArray()) Assert.Equal(RepeatFold.Kind(p[0].GetString()!, p[1].GetString()!), RepeatFold.Kind(p[0].GetString()!, p[2].GetString()!));
        foreach (var p in f.GetProperty("different").EnumerateArray()) Assert.NotEqual(RepeatFold.Kind(p[0].GetString()!, p[1].GetString()!), RepeatFold.Kind(p[0].GetString()!, p[2].GetString()!));
        foreach (var p in f.GetProperty("untouched").EnumerateArray()) Assert.False(RepeatFold.Complaint(p[0].GetString()!, p[2].GetString()!));
        var storm = f.GetProperty("storm"); var fold = new RepeatFold(); int per = storm.GetProperty("perMinute").GetInt32(), total = per * storm.GetProperty("minutes").GetInt32(), written = 0, told = 0;
        for (int i = 0; i <= total; i++)
        {
            if (fold.Pass(storm.GetProperty("level").GetString()!, storm.GetProperty("source").GetString()!, storm.GetProperty("text").GetString()!, Zero.AddSeconds(i * 60.0 / per), out var over)) written++;
            foreach (var o in over) { written++; told += int.Parse(System.Text.RegularExpressions.Regex.Match(o.Text, @"^ещё (\d+) ").Groups[1].Value); }
        }
        Assert.Equal(storm.GetProperty("written").GetInt32(), written); Assert.Equal(total - RepeatFold.PassPerWindow, told);   // nothing is lost: the counts add up
    }
}
