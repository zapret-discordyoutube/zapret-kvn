using System.Diagnostics;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-02: "NaiveProxy servers lose the connection on the Windows client in TUN mode, the user reconnects constantly". A REAL TUN on win10 carried by the real Naive test key that answers (never printed), held for
/// 100 seconds under steady traffic: one request every 5 s that only the TUN can carry (no proxy), the session's state and the helper's own log lines recorded. A drop shows as a failed request, a state change or a core exit.
[Collection("RealCores")]
public class RealNaiveTunTests
{
    [RealTunFact]
    public async Task Naive_TUN_holds_the_whole_machine_for_a_hundred_seconds_under_steady_traffic()
    {
        Assert.True(RealNaiveSlotFactAttribute.KeyFiles.Count > 0, "no real NaiveProxy test key on this machine");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-naivetun-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var node = PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-tun");
        var plan = RuntimePlanner.PlanTun(doc, node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns());
        var events = new List<string>(); var clock = Stopwatch.StartNew(); session.Event += e => { lock (events) events.Add($"{clock.Elapsed.TotalSeconds,6:0.0}s [{e.Kind}] {(e.Text.Length > 200 ? e.Text[..200] : e.Text)}"); };
        string timeline() { lock (events) return string.Join(" || ", events.TakeLast(14)); }
        var rounds = new List<string>(); int failed = 0; string? tun = null; var states = new List<string>();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200));
            await session.StartAsync(plan, cts.Token); tun = session.TunInterface; Assert.NotNull(tun); long upMs = clock.ElapsedMilliseconds;
            using var direct = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };   // no proxy: only the TUN can carry this
            for (int i = 0; i < 20; i++)
            {
                if (i == 8) Assert.True(await session.OpenBesideAsync(cts.Token), "the second connection did not come up in TUN mode: " + timeline());   // its client and relay must leave past the TUN like the first ones (2026-12-27)
                var t = Stopwatch.StartNew(); string result;
                try { var text = await direct.GetStringAsync("http://example.com/", cts.Token); result = text.Contains("Example Domain") ? "ok" : "wrong page"; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { result = e.GetType().Name + ": " + (e.InnerException?.Message ?? e.Message); }
                if (result != "ok") failed++;
                states.Add(session.State.ToString()); rounds.Add($"{clock.Elapsed.TotalSeconds:0}s {result} {t.ElapsedMilliseconds} ms {session.State}");
                await Task.Delay(TimeSpan.FromSeconds(5), cts.Token);
            }
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"naive TUN: up in {upMs} ms, {rounds.Count} rounds, {failed} failed; {string.Join(" | ", rounds.Where(r => !r.Contains(" ok ")).Take(6))}{Environment.NewLine}");
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        finally { await session.StopAsync(); }
        Assert.True(failed == 0 && states.All(s => s == "Connected"), $"{failed} of {rounds.Count} requests failed; states {string.Join(",", states.Distinct())}; rounds: {string.Join(" | ", rounds.Where(r => !r.Contains(" ok ")))} || events: {timeline()}");
    }
}
