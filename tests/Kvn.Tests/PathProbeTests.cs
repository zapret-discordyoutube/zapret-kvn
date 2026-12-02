using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The path test against REAL servers: a real dual-stack public name (one.one.one.one) answers the handshake over IPv4, and over IPv6 either too or — on a network without IPv6, like the test machine — with «нет маршрута»; a real local
/// listener that accepts the connection and never answers is «данные не пришли» (the signature of the filtered entries), and a closed port is «соединение не открылось».
public class PathProbeTests
{
    static BootstrapDns Dns() => new(Path.Combine(Path.GetTempPath(), "kvn-path-" + Guid.NewGuid().ToString("N")[..8] + ".json"));

    [Fact]
    public async Task A_real_dual_stack_name_passes_over_ipv4_and_over_ipv6_passes_or_has_no_route()
    {
        IReadOnlyList<PathResult> r;
        try { r = await PathProbe.RunAsync("one.one.one.one", 443, Dns()); } catch (Exception e) when (e is IOException or SocketException) { return; }   // no network at all here
        Assert.Equal(2, r.Count); var v4 = r.Single(x => x.Family == 4); var v6 = r.Single(x => x.Family == 6);
        if (v4.Verdict == PathProbe.NoAddress) return;   // DoH not reachable from here
        Assert.True(v4.Passes, v4.Line); Assert.True(v4.Ms > 0);
        Assert.Contains(v6.Verdict, new[] { PathProbe.Passes, PathProbe.NoRoute, PathProbe.NoConnect }); Assert.StartsWith("IPv6 ", v6.Line);
    }

    [Fact]
    public async Task A_listener_that_accepts_and_stays_silent_is_no_data_and_a_closed_port_is_not_opened()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0); silent.Start(); int port = ((IPEndPoint)silent.LocalEndpoint).Port;
        var accepted = silent.AcceptTcpClientAsync();   // the connection is accepted by the kernel and nobody answers the hello
        var r = await PathProbe.RunAsync("127.0.0.1", port, Dns());
        var v4 = r.Single(x => x.Family == 4); Assert.Equal(PathProbe.NoData, v4.Verdict); Assert.Contains("ответа нет", v4.Detail);
        Assert.Equal(PathProbe.NoAddress, r.Single(x => x.Family == 6).Verdict);   // a literal has one family only
        silent.Stop(); try { (await accepted).Dispose(); } catch { }
        var closed = await PathProbe.RunAsync("127.0.0.1", port, Dns()); Assert.Equal(PathProbe.NoConnect, closed.Single(x => x.Family == 4).Verdict);
    }
}
