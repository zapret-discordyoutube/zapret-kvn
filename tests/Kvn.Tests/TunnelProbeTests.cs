using Kvn.Cores;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// vpnbot 2026-12-23: the check of a running session asked cp.cloudflare.com alone, so an exit that only fails to open Cloudflare looked like a dead server. On a REAL session (real server of the test subscription, real template, real
/// cores) the first site is the real one on a port it never answers on, or an address the exit refuses (502): the line stays alive by the second one, and with no second one it is dead as before.
[Collection("RealCores")]
public class TunnelProbeTests
{
    const string Silent = "http://cp.cloudflare.com:81/generate_204", SilentToo = "http://connectivitycheck.gstatic.com:81/generate_204", Refused = "http://192.0.2.80/generate_204";

    [RealCoreFact]
    public async Task An_exit_that_does_not_open_one_site_is_alive_and_one_that_opens_none_is_dead()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-twosites-" + Guid.NewGuid().ToString("N")[..8]);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), PlanNode.From(RealLine.Vless(), "twosites-vless"), new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150)); 
        await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        var whole = await session.ProbeAsync(TimeSpan.FromSeconds(15), cts.Token); Console.WriteLine($"[two-sites] the session's own check: {whole.TotalMilliseconds:0} ms");
        // every case begins with a probe that remembers nothing; the requests are the session's own way: the local proxy, the real server, the real sites
        using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{session.InternalHttpPort}") }) { Timeout = Timeout.InfiniteTimeSpan };
        async Task<int> Status(string site, CancellationToken stop) { using var r = await http.GetAsync(site, HttpCompletionOption.ResponseHeadersRead, stop); return (int)r.StatusCode; }
        foreach (var (first, what) in new[] { (Silent, "silent"), (Refused, "refused") })
        {
            var notes = new List<string>(); var probe = new TunnelProbe(notes.Add); var clock = System.Diagnostics.Stopwatch.StartNew();
            await probe.AskAsync(new[] { first, TunnelProbe.Sites[1] }, TimeSpan.FromSeconds(15), Status, ct: cts.Token); Console.WriteLine($"[two-sites] first site {what}: {clock.ElapsedMilliseconds} ms; {string.Join(" | ", notes)}");
            Assert.Contains(new Uri(first).Host, Assert.Single(notes));
            clock.Restart(); await probe.AskAsync(new[] { first, TunnelProbe.Sites[1] }, TimeSpan.FromSeconds(15), Status, ct: cts.Token); Console.WriteLine($"[two-sites] again, the site that answered goes first: {clock.ElapsedMilliseconds} ms"); Assert.Single(notes);
        }
        var dead = await Assert.ThrowsAsync<SessionException>(() => session.ProbeAsync(TimeSpan.FromSeconds(6), cts.Token, new[] { Silent, SilentToo }));
        Assert.Equal("ProbeFailed", dead.Kind); Assert.Contains("cp.cloudflare.com", dead.Message); Assert.Contains("connectivitycheck.gstatic.com", dead.Message);
        using var stop = new CancellationTokenSource(500); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ProbeAsync(TimeSpan.FromSeconds(15), stop.Token, new[] { Silent, SilentToo }));
        await session.StopAsync();
    }
}
