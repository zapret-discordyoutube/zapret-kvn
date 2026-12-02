using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The kernel's own round-trip time of a live connection, against a REAL server: the number read passively must be near the time a real TCP connect to the same server took (the same path, one round trip). Needs administrator rights
/// (`tools/win10_admin_test.sh`); without them the kernel refuses to switch the statistics on and the test says so by returning (the failure to enable is reported in the message of the next assertion only when rights exist).
public class TcpRttTests
{
    [Theory]
    [InlineData("1.1.1.1", "one.one.one.one")]
    [InlineData("fra.download.datapacket.com", "fra.download.datapacket.com")]   // a farther real server (Frankfurt): the number is not a millisecond
    public async Task The_kernel_rtt_of_a_real_tls_connection_is_near_the_measured_connect_time(string host, string sni)
    {
        IPAddress address; try { address = IPAddress.TryParse(host, out var ip) ? ip : (await Dns.GetHostAddressesAsync(host)).First(a => a.AddressFamily == AddressFamily.InterNetwork); } catch (SocketException) { return; }
        var remote = new IPEndPoint(address, 443); double best = double.MaxValue; Socket? socket = null;
        for (int i = 0; i < 3; i++)   // the best of three connects: one slow first attempt (a cold route) says nothing about the path's round trip
        {
            var attempt = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); var clock = Stopwatch.StartNew();
            try { using var cts = new CancellationTokenSource(6000); await attempt.ConnectAsync(remote, cts.Token); } catch (Exception e) when (e is SocketException or OperationCanceledException) { attempt.Dispose(); if (i == 0) return; continue; }   // no route to the public server here
            best = Math.Min(best, clock.Elapsed.TotalMilliseconds); if (i == 2) socket = attempt; else attempt.Dispose();
        }
        if (socket is null) return; using var _ = socket; var local = (IPEndPoint)socket.LocalEndPoint!;
        if (!TcpRtt.Enable(local, remote)) { Assert.False(IsAdmin(), "the statistics could not be switched on although this test runs with administrator rights"); return; }
        // a real handshake: its acknowledgements are the samples the kernel keeps
        using var stream = new NetworkStream(socket, false); using var tls = new SslStream(stream, false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync(sni); (int SmoothedMs, int MinMs, int Samples)? rtt = null;
        for (int i = 0; i < 20 && rtt is null; i++) { rtt = TcpRtt.Read(local, remote); if (rtt is null) await Task.Delay(100); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-tcprtt-fields.txt"), $"{host}: best connect {best:0} ms; kernel smoothed {rtt?.SmoothedMs} min {rtt?.MinMs} samples {rtt?.Samples}\n");
        Assert.NotNull(rtt); Assert.True(rtt!.Value.Samples > 0); Assert.InRange(rtt.Value.SmoothedMs, 0, 2000);
        // the connect time is one round trip of the same path: the kernel's number is within a factor of three of it (plus a few ms of timer granularity)
        Assert.True(rtt.Value.MinMs <= best * 3 + 10 && rtt.Value.SmoothedMs * 3 + 10 >= best, $"{host}: kernel rtt {rtt.Value.SmoothedMs} ms (min {rtt.Value.MinMs}, {rtt.Value.Samples} samples) vs best connect {best:0} ms");
    }

    [Fact]
    public async Task A_loopback_pair_reads_a_tiny_rtt_and_a_closed_connection_reads_nothing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, port); using var server = await listener.AcceptTcpClientAsync();
        var local = (IPEndPoint)client.Client.LocalEndPoint!; var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
        if (!TcpRtt.Enable(local, remote)) { Assert.False(IsAdmin(), "could not switch the statistics on with administrator rights"); return; }
        var data = new byte[1000]; for (int i = 0; i < 5; i++) { await client.GetStream().WriteAsync(data); var buffer = new byte[1000]; int got = 0; while (got < 1000) got += await server.GetStream().ReadAsync(buffer.AsMemory(got)); await Task.Delay(30); }
        (int SmoothedMs, int MinMs, int Samples)? rtt = null; for (int i = 0; i < 20 && rtt is null; i++) { rtt = TcpRtt.Read(local, remote); if (rtt is null) await Task.Delay(50); }
        Assert.NotNull(rtt); Assert.InRange(rtt!.Value.SmoothedMs, 0, 50);
        client.Dispose(); server.Dispose(); await Task.Delay(300); Assert.Null(TcpRtt.Read(local, remote));
    }

    /// The kernel's block for a connection is sometimes noise (seen on loopback pairs: a «smoothed RTT» of 32763 ms or hundreds of millions). Counts how often, on fresh loopback pairs with real traffic, the raw block is implausible, and that `Read` never lets one through.
    [Fact]
    public async Task Read_never_returns_a_noise_block_from_the_kernel_over_many_fresh_loopback_pairs()
    {
        int raw = 0, noise = 0, passed = 0; var samples = new List<string>();
        for (int n = 0; n < 24; n++)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, port); using var server = await listener.AcceptTcpClientAsync();
            var local = (IPEndPoint)client.Client.LocalEndPoint!; var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
            if (!TcpRtt.Enable(local, remote)) { Assert.False(IsAdmin(), "could not switch the statistics on with administrator rights"); return; }
            var buffer = new byte[1000]; for (int i = 0; i < 6; i++) { await client.GetStream().WriteAsync(buffer); int got = 0; while (got < 1000) got += await server.GetStream().ReadAsync(buffer.AsMemory(got)); await Task.Delay(120); }
            var all = TcpRtt.ReadAll(local, remote); if (all is null) continue; raw++;
            if (!TcpRtt.Plausible(all)) { noise++; if (samples.Count < 2) samples.Add(string.Join(",", all)); }
            var read = TcpRtt.Read(local, remote); if (read is { } r) { passed++; Assert.True(r.SmoothedMs <= 50, $"Read let a noise block through: {r.SmoothedMs} ms, counters {string.Join(",", all)}"); }
        }
        Assert.True(raw > 0); Assert.True(passed > 0, $"no plausible block in {raw} reads ({noise} noise): {string.Join(" | ", samples)}");
    }

    static bool IsAdmin() { using var id = System.Security.Principal.WindowsIdentity.GetCurrent(); return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
}
