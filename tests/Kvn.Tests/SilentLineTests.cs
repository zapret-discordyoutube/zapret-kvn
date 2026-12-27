using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Outage;
using Kvn.Services;
using Xunit;

namespace Kvn.Tests;

/// Pieces of real journals of the owner's phone (sites are numbers), the same file the Android module is held to (`SilentLineTest`). Here they go through the reader of the Clash API, which lists only open connections.
public class SilentLineTests
{
    static readonly JsonElement Pieces = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "silent-line-cases.json"))).RootElement;

    static JsonObject Connection(string id, string host, long up, long down) => new() { ["id"] = id, ["upload"] = up, ["download"] = down, ["chains"] = new JsonArray("proxy-naive-1", "proxy"), ["metadata"] = new JsonObject { ["network"] = "tcp", ["host"] = host } };

    static List<(long At, bool LineCarries)> Told(JsonElement piece, Func<long, IEnumerable<LineFlow>>? more = null)
    {
        var rule = new SilentLine(); long total = 1, before = long.MinValue; var told = new List<(long, bool)>();
        foreach (var w in piece.GetProperty("windows").EnumerateArray())
        {
            long now = w.GetProperty("t").GetInt64(); total += w.GetProperty("down").GetInt64(); var flows = new List<LineFlow>(); int n = 0;
            foreach (var f in piece.GetProperty("flows").EnumerateArray())
            {
                long start = f.GetProperty("start").GetInt64(), end = f.GetProperty("end").GetInt64(); n++;
                if (start <= now && end > before) flows.Add(new($"f{n}", "site " + f.GetProperty("site").GetInt64(), 1_000_000 + start, end <= now ? 1_000_000 + end : 0, f.GetProperty("up").GetInt64(), f.GetProperty("down").GetInt64()));
            }
            before = now; flows.Add(new("the rest", "site 0", 0, 0, 10_000, total)); if (more is not null) flows.AddRange(more(now));
            if (rule.Observe(flows, 1_000_000 + now) is { } a) told.Add((now, a.LineCarries));
        }
        return told;
    }

    [Fact]
    public void Every_piece_of_a_real_journal_is_judged_as_on_Android()
    {
        Assert.True(Pieces.GetArrayLength() >= 10);
        foreach (var p in Pieces.EnumerateArray()) Assert.Equal(p.GetProperty("name").GetString() + ": " + string.Join(", ", p.GetProperty("alarms").EnumerateArray().Select(a => (a[0].GetInt64(), a[1].GetBoolean()))), p.GetProperty("name").GetString() + ": " + string.Join(", ", Told(p)));
    }

    [Fact]
    public void An_answered_new_connection_keeps_the_line() { foreach (var p in Pieces.EnumerateArray()) Assert.Empty(Told(p, now => new[] { new LineFlow($"page {now}", "site 99", 1_000_000 + now, 0, 500, 3_000) })); }

    /// The phone's case as the API of the core shows it: a connection that ended is simply gone from the list.
    [Fact]
    public void The_reader_tells_the_silence_of_the_phone_within_ten_seconds()
    {
        var p = Pieces.EnumerateArray().First(x => x.GetProperty("name").GetString() == "owner-2026-12-27"); var reader = new SilentLineReader(); long total = 1, lastByte = 0; long? told = null;
        foreach (var w in p.GetProperty("windows").EnumerateArray())
        {
            long now = w.GetProperty("t").GetInt64(), down = w.GetProperty("down").GetInt64(); total += down; if (down > 0) lastByte = now;
            var list = new JsonArray(Connection("old", "a", 9_000, total)); int n = 0;
            foreach (var f in p.GetProperty("flows").EnumerateArray()) { n++; if (f.GetProperty("start").GetInt64() <= now && f.GetProperty("end").GetInt64() > now) list.Add(Connection("w" + n, "b", 2_500, 0)); }
            using var doc = JsonDocument.Parse(new JsonObject { ["connections"] = list }.ToJsonString());
            if (reader.Observe(doc.RootElement, "line", _ => true, 1_000_000 + now) is not null) told ??= now;
        }
        Assert.NotNull(told); Assert.InRange(told!.Value - lastByte, 0, 12_000);
    }
}
