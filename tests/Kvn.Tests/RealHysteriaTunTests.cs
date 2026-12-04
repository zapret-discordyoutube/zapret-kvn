using System.Diagnostics;
using Kvn.Cores; using Kvn.Runtime; using Xunit;
namespace Kvn.Tests;

/// The official Hysteria client in TUN mode with a REAL Hysteria2 key (never printed): its own connection to the server must leave the TUN by address (HelperOutsideTun), and the whole machine's traffic, which only
/// the TUN can carry here (no proxy), must come back. Field report 2026-12-04: NaiveProxy and Hysteria failed in TUN while VLESS worked, because the helpers' own packets were caught by the adapter and sing-box 1.14
/// never dialled them after its process pre-match.
[Collection("RealCores")]
public class RealHysteriaTunTests
{
    [RealTunFact]
    public async Task Hysteria_TUN_carries_the_whole_machine_with_its_own_server_outside_the_adapter()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-hytun-" + Guid.NewGuid().ToString("N")[..8]);
        var node = PlanNode.From(RealData.ImportAll().First(x => x.source == "hysteria2").node, "hysteria-tun");
        var plan = RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns());
        var events = new List<string>(); session.Event += e => { lock (events) events.Add($"[{e.Kind}] {e.Text}"); };
        int ok = 0; var rounds = new List<string>();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await session.StartAsync(plan, cts.Token);
            using var direct = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };   // no proxy: only the TUN can carry this
            for (int i = 0; i < 5; i++)
            {
                var t = Stopwatch.StartNew();
                try { var text = await direct.GetStringAsync("http://example.com/", cts.Token); if (text.Contains("Example Domain")) ok++; rounds.Add($"ok {t.ElapsedMilliseconds} ms"); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { rounds.Add(e.GetType().Name); }
                await Task.Delay(1000, cts.Token);
            }
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | {string.Join(" / ", e.Tail.TakeLast(6))}"); }
        finally { await session.StopAsync(); }
        lock (events) Assert.Contains(events, e => e.Contains("сервер Hysteria вне TUN"));
        Assert.True(ok == 5, $"{ok} of 5 requests through the TUN: {string.Join(" | ", rounds)}");
    }
}
