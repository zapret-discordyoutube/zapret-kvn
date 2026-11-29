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
    [Fact]
    public async Task The_kernel_rtt_of_a_real_tls_connection_is_near_the_measured_connect_time()
    {
        var remote = new IPEndPoint(IPAddress.Parse("1.1.1.1"), 443); using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var clock = Stopwatch.StartNew();
        try { using var cts = new CancellationTokenSource(6000); await socket.ConnectAsync(remote, cts.Token); } catch (Exception e) when (e is SocketException or OperationCanceledException) { return; }   // no route to the public server here
        double connectMs = clock.Elapsed.TotalMilliseconds; var local = (IPEndPoint)socket.LocalEndPoint!;
        if (!TcpRtt.Enable(local, remote)) { Assert.False(IsAdmin(), "the statistics could not be switched on although this test runs with administrator rights"); return; }
        // a real handshake: its acknowledgements are the samples the kernel keeps
        using var stream = new NetworkStream(socket, false); using var tls = new SslStream(stream, false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync("one.one.one.one"); (int SmoothedMs, int MinMs, int Samples)? rtt = null;
        for (int i = 0; i < 20 && rtt is null; i++) { rtt = TcpRtt.Read(local, remote); if (rtt is null) await Task.Delay(100); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-tcprtt-fields.txt"), $"connect {connectMs:0} ms; fields: {string.Join(' ', TcpRtt.ReadAll(local, remote) ?? Array.Empty<int>())}\n");   // the real counters, to check which index is which
        Assert.NotNull(rtt); Assert.True(rtt!.Value.Samples > 0);
        Assert.InRange(rtt.Value.SmoothedMs, 0, 2000);
        // the handshake time of the connect is one round trip: the kernel's number is within a factor of three of it (plus a few ms for the timer granularity)
        Assert.True(rtt.Value.SmoothedMs <= connectMs * 3 + 10 && rtt.Value.SmoothedMs * 3 + 10 >= connectMs, $"kernel rtt {rtt.Value.SmoothedMs} ms (min {rtt.Value.MinMs}, {rtt.Value.Samples} samples) vs measured connect {connectMs:0} ms");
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

    static bool IsAdmin() { using var id = System.Security.Principal.WindowsIdentity.GetCurrent(); return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
}
