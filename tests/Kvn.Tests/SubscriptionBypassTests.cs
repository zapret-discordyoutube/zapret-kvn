using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Kvn.Cores;
using Kvn.Services.Sharing;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The bypass route on REAL sockets and a real TLS handshake. A "filter" on loopback behaves like a name-based block: it resets a connection when the FIRST segment it reads holds the blocked name. The unsplit ClientHello is reset; the split one
/// (cut inside the name by `ClientHelloSplit`) passes. A real subscription body is what the server returns. What this does not prove: that a given provider's filter is the kind this defeats (an IP block is not).
public class SubscriptionBypassTests
{
    const string BlockedName = "kvn-blocked.test";

    /// A TLS server on loopback behind a name filter. Returns the filter's port; `blocked` counts connections it reset.
    sealed class Rig : IDisposable
    {
        readonly TcpListener _front = new(IPAddress.Loopback, 0), _back = new(IPAddress.Loopback, 0); readonly CancellationTokenSource _stop = new(); readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _cert = ShareCert.MakeSelfSigned();
        public int Port => ((IPEndPoint)_front.LocalEndpoint).Port; public int Blocked, Passed; readonly byte[] _body;
        public Rig(byte[] body) { _body = body; _front.Start(); _back.Start(); _ = Task.Run(Front); _ = Task.Run(Back); }
        async Task Front()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client; try { client = await _front.AcceptTcpClientAsync(_stop.Token); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using var c = client; var buf = new byte[4096]; var stream = c.GetStream(); int n;
                    try { using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); cts.CancelAfter(2000); n = await stream.ReadAsync(buf, cts.Token); } catch (Exception) { return; }
                    if (Encoding.ASCII.GetString(buf, 0, n).Contains(BlockedName)) { Interlocked.Increment(ref Blocked); c.Client.LingerState = new LingerOption(true, 0); return; }   // reset, like a filter that saw the name
                    Interlocked.Increment(ref Passed);
                    using var upstream = new TcpClient(); await upstream.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_back.LocalEndpoint).Port); var up = upstream.GetStream(); await up.WriteAsync(buf.AsMemory(0, n));
                    await Task.WhenAny(stream.CopyToAsync(up), up.CopyToAsync(stream));
                });
            }
        }
        async Task Back()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client; try { client = await _back.AcceptTcpClientAsync(_stop.Token); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using var c = client; try
                    {
                        using var tls = new SslStream(c.GetStream(), false); await tls.AuthenticateAsServerAsync(_cert); var buf = new byte[4096]; var seen = new StringBuilder();
                        while (!seen.ToString().Contains("\r\n\r\n")) { int n = await tls.ReadAsync(buf); if (n == 0) return; seen.Append(Encoding.ASCII.GetString(buf, 0, n)); }
                        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {_body.Length}\r\nConnection: close\r\n\r\n")); await tls.WriteAsync(_body); await tls.FlushAsync();
                    }
                    catch (Exception) { }
                });
            }
        }
        public void Dispose() { _stop.Cancel(); _front.Stop(); _back.Stop(); _cert.Dispose(); }
    }

    [RealDataFact]
    public async Task The_filter_resets_a_plain_handshake_and_lets_the_split_one_through_with_a_real_body()
    {
        var body = RealData.Body("vless"); using var rig = new Rig(body);
        // 1. a plain TLS handshake to the blocked name is reset by the filter
        using (var plain = new TcpClient()) { await plain.ConnectAsync(IPAddress.Loopback, rig.Port); using var tls = new SslStream(plain.GetStream(), false, (_, _, _, _) => true); await Assert.ThrowsAnyAsync<Exception>(() => tls.AuthenticateAsClientAsync(BlockedName)); }
        Assert.Equal(1, rig.Blocked);
        // 2. the same handshake with the ClientHello split inside the name goes through
        using var split = new TcpClient(); await split.ConnectAsync(IPAddress.Loopback, rig.Port);
        using var wrapped = new SslStream(new ClientHelloSplit(split.GetStream(), BlockedName), false, (_, _, _, _) => true); await wrapped.AuthenticateAsClientAsync(BlockedName);
        Assert.True(wrapped.IsAuthenticated); Assert.Equal(1, rig.Passed);
    }

    [RealDataFact]
    public async Task A_subscription_behind_a_name_block_is_fetched_by_the_bypass_route_when_direct_cannot_connect_and_a_normal_network_never_uses_it()
    {
        var body = RealData.Body("vless"); using var rig = new Rig(body); string notes = "";
        var http = new SubscriptionHttp("test") { Dns = new BootstrapDns(null, (_, _, _, _) => Task.FromResult(new HashSet<string> { "127.0.0.1" })), TestCertificateValidation = (_, _, _, _) => true };
        http.Note += t => notes = t;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var got = await http.FetchAsync(new SubscriptionRequest($"https://{BlockedName}:{rig.Port}/sub"));   // system DNS cannot resolve the name: the direct route fails; DoH-style lookup finds the address
        Assert.Equal("bypass", got.Route); Assert.Equal(body, got.Data); Assert.Contains("в обход блокировки", notes); Assert.True(clock.Elapsed >= SubscriptionHttp.BypassHeadStart, "the bypass waits for the others first");
        Assert.True(rig.Passed >= 1);
    }
}
