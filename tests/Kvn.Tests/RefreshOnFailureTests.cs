using System.Text;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The vpnbot coordinator 2026-12-03: apps kept dialling lines the service had deleted since their last fetch (11 fails, 0 successes). A failed line's subscription is fetched again before the next line is picked, and lines the fresh
/// fetch no longer lists leave the list at once. Real data: the test person's real subscription body, real cores; the dead line is one of its real links pointed at a closed local port, and the next fetch no longer lists it.
[Collection("RealCores")]
public class RefreshOnFailureTests
{
    [RealCoreFact]
    public async Task A_failed_line_refreshes_its_subscription_and_a_line_the_service_removed_is_never_dialled_again()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-rof-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var (nodes, _, _) = Kvn.Import.SubscriptionPayload.Parse(RealData.Body("vless")); var links = nodes.Select(n => n.Link).Where(l => l.StartsWith("vless://", StringComparison.Ordinal)).ToList(); Assert.True(links.Count >= 3, "the real subscription has too few lines");
        int closed; { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); closed = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        var dead = System.Text.RegularExpressions.Regex.Replace(links[0], @"@[^:/?#]+:\d+", $"@127.0.0.1:{closed}"); Assert.NotEqual(links[0], dead);
        using var srv = new RealBodyServer(Encoding.UTF8.GetBytes(string.Join("\n", new[] { dead }.Concat(links.Skip(1)))));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var sub = await lib.AddSubscriptionAsync("vless", srv.Url);
        var deadServer = lib.State.Servers.Single(s => s.Link == dead);
        // the service removes that line, and the app's copy is older than the refresh interval
        srv.Body = Encoding.UTF8.GetBytes(string.Join("\n", links.Skip(1))); sub.UpdatedAt = DateTime.Now - ConnectionSupervisor.RefreshOnFailureEvery - TimeSpan.FromMinutes(1); int hitsBefore = srv.Hits;
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { SameServerDelay = TimeSpan.FromMilliseconds(500), NetworkPoll = TimeSpan.FromMinutes(5) };
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(l); }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        string failure = ""; try { await sup.ConnectAsync(deadServer, TunnelMode.Proxy, ct: cts.Token); } catch (Exception e) { failure = e.GetType().Name + ": " + e.Message; }   // the next lines may or may not answer from this machine: the facts under test are the refresh and the removal
        // in proxy mode the dead line comes up first and the dead-line detector leaves it within seconds (that switch refreshes too): wait for the refresh, as the silent-line test waits for its switch
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && !(srv.Hits > hitsBefore && !lib.State.Servers.Any(s => s.Link == dead) && svc.Current?.Id != deadServer.Id)) await Task.Delay(300, cts.Token);   // the switch comes AFTER the refresh: a look in between still saw the dead line (gate of 1.0.13)
        string[] lines; lock (log) lines = log.ToArray();
        Assert.True(srv.Hits > hitsBefore, $"the subscription was not fetched again after the failure ({failure}): " + string.Join(" | ", lines));
        Assert.Contains(lines, l => l.Contains("[refresh-on-failure]"));
        Assert.DoesNotContain(lib.State.Servers, s => s.Link == dead);   // the removed line left the list
        Assert.NotEqual(deadServer.Id, svc.Current?.Id ?? "");
        // a second failure within the interval does not fetch again
        int hitsAfter = srv.Hits; try { await sup.DisconnectAsync(); } catch (Exception) { }
        var other = lib.State.Servers.First(s => s.SubscriptionId == sub.Id); var dead2 = lib.AddLink(System.Text.RegularExpressions.Regex.Replace(links[1], @"@[^:/?#]+:\d+", $"@127.0.0.1:{closed}")); dead2.SubscriptionId = sub.Id;
        try { await sup.ConnectAsync(dead2, TunnelMode.Proxy, ct: cts.Token); } catch (Exception) { }
        Assert.Equal(hitsAfter, srv.Hits);
        try { await sup.DisconnectAsync(); } catch (Exception) { }
    }
}
