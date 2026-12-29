using System.Diagnostics;
using Kvn.Services;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// Closing the program used to wait 6 s when the update sharing was still looking for a router (the journal of 2026-12-01: two exits within 5 s of the start took 6000 ms each). Proven with REAL sockets: the router search goes
/// to an address where nothing answers, so it really runs its whole time, and the closing must not wait for it.
[Collection("Timed")]
public class ClosingTests
{
    static InternetSide Side(int deadPort) => new("zapret-kvn-next", new PeerBook(null, allowLocal: true), mapperFactory: port => new PortMapper(port, gatewayFinder: () => SharePortMap.FindGatewayAsync(8.0, target: ("127.0.0.1", deadPort), allowLoopback: true)), host: "127.0.0.1", allowLoopback: true);
    static int DeadUdpPort() { using var u = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)); return ((System.Net.IPEndPoint)u.Client.LocalEndPoint!).Port; }

    [RealCoreFact]
    public async Task Stopping_the_internet_sharing_while_it_searches_for_a_router_does_not_wait_for_the_search()
    {
        var files = new InstalledFiles(RealCoreFactAttribute.CoreDir, SharingInteropTests.RealFiles()); var clock = Stopwatch.StartNew();
        var control = Side(DeadUdpPort()); await control.StartAsync(files, "0.9.0.34");   // no cancel: the search runs to its end
        Assert.True(clock.Elapsed > TimeSpan.FromSeconds(6), $"the control search ended after {clock.Elapsed.TotalSeconds:0.0} s: the case is not the slow one, the test proves nothing"); await control.StopAsync();
        var side = Side(DeadUdpPort()); clock.Restart(); var start = side.StartAsync(files, "0.9.0.34");
        await Task.Delay(1000); side.CancelStart();   // what the closing of the program does first
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"the abandoned search still took {clock.Elapsed.TotalSeconds:0.0} s");
        var stop = Stopwatch.StartNew(); await side.StopAsync(); Assert.True(stop.Elapsed < TimeSpan.FromSeconds(2), $"stopping afterwards took {stop.Elapsed.TotalSeconds:0.0} s");
    }
}
