using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Parity of the per-program traffic and of the history with Python (tools/golden_history.py), on REAL answers of the clash API: a real sing-box session with a real VLESS server carried requests of two programs
/// (testhost.exe and curl.exe, recorded by the recorder test of RealCoreTests; the server's name is replaced in the recording).
public class TrafficTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "history.golden.json")))!;
    static readonly JsonArray Recorded = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "clash.recorded.json")))!;
    static string S(JsonNode? n) => n!.GetValue<string>();
    static readonly DateTimeOffset Base = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    /// Python's `datetime(2026, 11, 28, 10, 0, 0, 123456) + timedelta(seconds=x)`: microseconds, rounded the way timedelta does.
    static DateTimeOffset At(double seconds) => Base.AddTicks(1234560 + (long)Math.Round(seconds * 1e6, MidpointRounding.ToEven) * 10);

    static ProcessTrafficSnapshot Snap(string exe, long up, long down, string route) => new(exe, up, down, 1, 1, route, 0, 0, "", 0, 0);

    [Fact]
    public void The_per_program_traffic_of_every_real_answer_equals_the_Python_collector()
    {
        var collector = new ProcessTrafficCollector(); var snapshots = (JsonArray)Golden["snapshots"]!; Assert.Equal(Recorded.Count, snapshots.Count); int rows = 0; var programs = new HashSet<string>(); var routes = new HashSet<string>();
        for (int i = 0; i < Recorded.Count; i++)
        {
            using var doc = JsonDocument.Parse(Recorded[i]!["payload"]!.ToJsonString()); var got = collector.Collect(doc.RootElement, Recorded[i]!["at"]!.GetValue<double>() + 1000.0);
            var want = ((JsonArray)snapshots[i]!).Cast<JsonObject>().ToList(); Assert.True(want.Count == got.Count, $"snapshot {i}: {got.Count} programs vs {want.Count}");
            for (int k = 0; k < want.Count; k++)
            {
                var w = want[k]; var g = got[k]; rows++; programs.Add(g.Exe); routes.Add(g.Route);
                Assert.True(S(w["exe"]) == g.Exe && w["upload"]!.GetValue<long>() == g.Upload && w["download"]!.GetValue<long>() == g.Download && w["connections"]!.GetValue<int>() == g.Connections && w["total_connections"]!.GetValue<int>() == g.TotalConnections
                    && S(w["route"]) == g.Route && w["proxy_bytes"]!.GetValue<long>() == g.ProxyBytes && w["direct_bytes"]!.GetValue<long>() == g.DirectBytes && S(w["top_host"]) == g.TopHost, $"snapshot {i}, row {k}: {g} vs {w.ToJsonString()}");
                Assert.True(Math.Abs(w["down_speed"]!.GetValue<double>() - g.DownSpeed) <= 1e-9 * Math.Max(1, g.DownSpeed) && Math.Abs(w["up_speed"]!.GetValue<double>() - g.UpSpeed) <= 1e-9 * Math.Max(1, g.UpSpeed), $"snapshot {i}, row {k}: speeds {g.DownSpeed}/{g.UpSpeed} vs {w["down_speed"]}/{w["up_speed"]}");
            }
        }
        Assert.True(rows >= 25 && programs.Count >= 2 && routes.Contains("proxy") && routes.Contains("mixed"), $"the recording must show several programs and the proxy and mixed routes ({rows} rows, {string.Join(",", programs)}, {string.Join(",", routes)})");
    }

    sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = At(0); public readonly string Dir = Path.Combine(Path.GetTempPath(), "kvn-history-" + Guid.NewGuid().ToString("N")[..8]); public int Writes; public string LastWrite = "";
        public Rig() { Directory.CreateDirectory(Dir); }
        public TrafficHistory Make(string? existing = null) { var file = Path.Combine(Dir, Guid.NewGuid().ToString("N")[..6] + ".json"); if (existing is not null) File.WriteAllText(file, existing); var ids = 0; var h = new TrafficHistory(file, () => Now, () => $"id-{ids++}"); h.Written += t => { Writes++; LastWrite = t; }; Files[h] = file; return h; }
        public Dictionary<TrafficHistory, string> Files = new();
        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
    }

    static string DailyJson(Dictionary<string, (long Upload, long Download)> d) { var o = new JsonObject(); foreach (var k in d.Keys.OrderBy(x => x, StringComparer.Ordinal)) o[k] = new JsonObject { ["upload"] = d[k].Upload, ["download"] = d[k].Download }; return o.ToJsonString(); }
    static string DailyJson(JsonNode? n) { var src = (JsonObject)n!; var o = new JsonObject(); foreach (var k in src.Select(kv => kv.Key).OrderBy(x => x, StringComparer.Ordinal)) o[k] = new JsonObject { ["upload"] = src[k]!["upload"]!.GetValue<long>(), ["download"] = src[k]!["download"]!.GetValue<long>() }; return o.ToJsonString(); }

    static JsonNode WithoutNewFields(string text)
    {
        var root = JsonNode.Parse(text)!;
        foreach (var session in root["sessions"]!.AsArray()) if (session?["processes"] is JsonObject ps) foreach (var (_, p) in ps) if (p is JsonObject o) { o.Remove("path"); o.Remove("hosts"); }
        return root;
    }

    [Fact]
    public void Each_program_keeps_its_file_and_busiest_sites_through_the_save_and_the_periods_merge_them()
    {
        using var rig = new Rig(); var history = rig.Make(); var collector = new ProcessTrafficCollector();
        rig.Now = At(0); history.StartSession("Test node", "singbox");
        List<ProcessTrafficSnapshot> last = new();
        for (int i = 0; i < Recorded.Count; i++) { rig.Now = At(i * 0.4); using var doc = JsonDocument.Parse(Recorded[i]!["payload"]!.ToJsonString()); last = collector.Collect(doc.RootElement, Recorded[i]!["at"]!.GetValue<double>() + 1000.0); history.UpdateSession(last); }
        // the real answers name each program's file and the sites it opened; a site of a connection that already closed is still counted
        var busiest = last.First(); Assert.EndsWith(busiest.Exe, busiest.Path, StringComparison.OrdinalIgnoreCase); Assert.NotEmpty(busiest.Hosts); Assert.True(busiest.Hosts.Count <= ProcessTrafficCollector.HostsKept);
        Assert.True(busiest.Hosts.Zip(busiest.Hosts.Skip(1)).All(p => p.First.Bytes >= p.Second.Bytes), "sites are sorted, the busiest first");
        rig.Now = At(Recorded.Count * 0.4 + 5); history.EndSession();
        // a second session of the same programs: the period sums them, keeps the file, merges the sites and counts the sessions
        rig.Now = At(3600); history.StartSession("Second node", "singbox"); history.UpdateSession(last); rig.Now = At(3700); history.EndSession(); rig.Now = At(3800);
        var reloaded = rig.Make(history.Serialize());   // the same text read by a new instance: what the app sees after a restart
        reloaded.Load();
        var totals = reloaded.ProgramTotals(30); var top = totals.First(t => string.Equals(t.Exe, busiest.Exe, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, top.Sessions); Assert.Equal(busiest.Path, top.Path); Assert.Equal((busiest.Upload + busiest.Download) * 2, top.Upload + top.Download);
        Assert.Equal(busiest.Hosts[0].Host, top.Hosts[0].Host); Assert.Equal(busiest.Hosts[0].Bytes * 2, top.Hosts[0].Bytes);
        // a file of the older format (no path, no sites) still reads, with empty ones
        var old = rig.Make(S(((JsonObject)Golden["result"]!)["serialized"])); old.Load(); Assert.All(old.ProgramTotals(3650), t => { Assert.Equal("", t.Path); Assert.Empty(t.Hosts); });
    }

    [Fact]
    public void A_whole_session_is_written_summed_and_queried_like_in_Python()
    {
        using var rig = new Rig(); var history = rig.Make(); var collector = new ProcessTrafficCollector(); int n = Recorded.Count;
        rig.Now = At(0); history.StartSession("Test node", "singbox");
        for (int i = 0; i < n; i++)
        {
            rig.Now = At(i * 0.4); using var doc = JsonDocument.Parse(Recorded[i]!["payload"]!.ToJsonString()); history.UpdateSession(collector.Collect(doc.RootElement, Recorded[i]!["at"]!.GetValue<double>() + 1000.0));
            if (i % 7 == 6) history.SavePeriodic();
        }
        rig.Now = At(n * 0.4 + 5); history.EndSession();
        rig.Now = At(n * 0.4 + 3600); history.StartSession("Second node", "xray");
        history.UpdateSession(new[] { Snap("chrome.exe", 1000, 2000, "proxy") }); history.UpdateSession(new[] { Snap("chrome.exe", 1500, 2600, "direct"), Snap("curl.exe", 10, 20, "direct") });
        rig.Now = At(n * 0.4 + 3700); history.EndSession(); rig.Now = At(n * 0.4 + 7200);
        var want = (JsonObject)Golden["result"]!;
        // The Python file plus two fields of 2026-12-07 (each program's «path» and «hosts», for the «Программы» page): without them the text is still the Python one, as JSON; a periodic save writes only a change.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(S(want["serialized"])), WithoutNewFields(history.Serialize())), "the history file differs from the Python one beyond path/hosts");
        Assert.True(rig.Writes <= want["writes"]!.GetValue<int>() && rig.Writes >= 4, $"writes {rig.Writes}"); Assert.True(JsonNode.DeepEquals(JsonNode.Parse(S(want["last_write"])), WithoutNewFields(rig.LastWrite)));
        Assert.Contains("\"path\":", history.Serialize());
        Assert.Equal(want["sessions"]!.AsArray().Count, history.Sessions(30).Count); Assert.Equal(DailyJson(want["daily"]), DailyJson(history.DailyTotals(30)));
        var processes = history.ProcessTotals(30); var wantProcesses = (JsonObject)want["processes"]!; Assert.Equal(wantProcesses.Count, processes.Count);
        foreach (var (exe, v) in wantProcesses) { var p = processes[exe]; Assert.True(p.Upload == v!["upload"]!.GetValue<long>() && p.Download == v["download"]!.GetValue<long>() && p.Route == S(v["route"]), exe); }
        Assert.Equal(want["sessions_one_day"]!.GetValue<int>(), history.Sessions(1).Count); Assert.Equal(DailyJson(want["daily_one_day"]), DailyJson(history.DailyTotals(1)));
        Assert.True(processes.Count >= 2 && history.Sessions(30).Count == 2);
    }

    [Fact]
    public void A_file_with_impossible_counters_a_broken_session_or_garbage_is_loaded_and_repaired_like_in_Python()
    {
        using var rig = new Rig(); rig.Now = At(Recorded.Count * 0.4 + 7200);
        foreach (var w in ((JsonArray)Golden["loads"]!).Cast<JsonObject>())
        {
            var history = rig.Make(S(w["text"])); history.Load(); var name = S(w["name"]);
            Assert.True(S(w["serialized"]) == history.Serialize(), $"{name}: serialized\n C# {history.Serialize()}\n Py {S(w["serialized"])}");
            var after = File.Exists(rig.Files[history]) ? File.ReadAllText(rig.Files[history]) : null;
            Assert.True(DailyJson(w["daily"]) == DailyJson(history.DailyTotals(3650)), $"{name}: daily"); Assert.Equal(w["sessions_all"]!.GetValue<int>(), history.Sessions(3650).Count); Assert.Equal(w["sessions_30"]!.GetValue<int>(), history.Sessions(30).Count);
            if (w["file_after"] is { } fa) Assert.True(S(fa) == after, $"{name}: the repaired file\n C# {after}\n Py {S(fa)}");
        }
        var c = (JsonObject)Golden["cleanup"]!; var sanitised = ((JsonArray)Golden["loads"]!).Cast<JsonObject>().First(x => S(x["name"]) == "sanitised");
        var loaded = rig.Make(S(sanitised["text"])); loaded.Load(); rig.Now = At(86400 * 3); loaded.StartSession("After load", "singbox"); loaded.EndSession();
        Assert.Equal(S(c["serialized"]), loaded.Serialize()); Assert.Equal(c["sessions_all"]!.GetValue<int>(), loaded.Sessions(3650).Count); Assert.Equal(DailyJson(c["daily"]), DailyJson(loaded.DailyTotals(3650)));
    }

    [Fact]
    public void Sizes_are_written_like_the_history_page_of_Python_including_ties_that_round_to_even()
    {
        var formats = (JsonArray)Golden["formats"]!; Assert.True(formats.Count >= 15);
        foreach (var f in formats.Cast<JsonArray>()) Assert.Equal(f[1]!.GetValue<string>(), ByteFormat.Format(f[0]!.GetValue<long>()));
    }
}

