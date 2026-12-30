using System.Net.Sockets;
using System.Text;
namespace Kvn.Cores;

/// A SOCKS5 CONNECT through a loopback relay with username/password. The Amnezia handshake is lazy: it starts with the first traffic,
/// so the readiness check has to send some. Any CONNECT reply proves the relay answered; `true` means the target was reached through the tunnel.
public static class Socks5Probe
{
    public static async Task<bool> ConnectAsync(int relayPort, string user, string password, string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        try
        {
            using var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", relayPort, cts.Token); var s = c.GetStream();
            var u = Encoding.ASCII.GetBytes(user); var p = Encoding.ASCII.GetBytes(password);
            await s.WriteAsync(new byte[] { 5, 1, 2 }, cts.Token); var method = await ReadAsync(s, 2, cts.Token); if (method[1] != 2) return false;
            await s.WriteAsync(new[] { (byte)1, (byte)u.Length }.Concat(u).Concat(new[] { (byte)p.Length }).Concat(p).ToArray(), cts.Token);
            if ((await ReadAsync(s, 2, cts.Token))[1] != 0) return false;
            // an address goes as an address: a relay asked for the name «1.1.1.1» would look for it in the DNS
            var h = System.Net.IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? new byte[] { 1 }.Concat(ip.GetAddressBytes()).ToArray() : new byte[] { 3, (byte)host.Length }.Concat(Encoding.ASCII.GetBytes(host)).ToArray();
            await s.WriteAsync(new byte[] { 5, 1, 0 }.Concat(h).Concat(new[] { (byte)(port >> 8), (byte)port }).ToArray(), cts.Token);
            return (await ReadAsync(s, 2, cts.Token))[1] == 0;
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    /// One HTTPS request through the relay (`HEAD path`), proving a real egress: SOCKS5 CONNECT by domain name (the far side resolves it), TLS to that name,
    /// an HTTP status line back. Returns null on success, otherwise the reason (never longer than `timeout` in total).
    public static async Task<string?> HttpsAsync(int relayPort, string user, string password, string host, string path, TimeSpan timeout, CancellationToken ct) => (await HttpsStagedAsync(relayPort, user, password, host, path, timeout, null, ct)).Error;

    /// What one start probe got to (vpnbot/owner 2026-12-05: «everything should open»; failed starts on some networks had the first requests time out while later ones through the same tunnel answered). `Accepted`: the relay's
    /// CONNECT reply came, and the stock naive and Hysteria clients send it only after the server took the stream (measured on win10: naive with a dead server address sends no reply at all), so the line is alive and only the site behind it is slow.
    public readonly record struct Staged(string? Error, bool Accepted, long AcceptedMs);

    /// `taken` is called the moment the server takes the stream, long before the answer. `afterAccept`: once the server took the stream, the TLS and the HTTP answer get this long instead of what is left of `timeout` (a slow mobile path needs more than 4 s for a TLS handshake through a fresh tunnel).
    public static async Task<Staged> HttpsStagedAsync(int relayPort, string user, string password, string host, string path, TimeSpan timeout, TimeSpan? afterAccept, CancellationToken ct, Action? taken = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout); var clock = System.Diagnostics.Stopwatch.StartNew(); long acceptedMs = -1; string step = "connecting to the relay";
        try
        {
            using var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", relayPort, cts.Token); var s = c.GetStream(); step = $"waiting for the server, relay reached in {clock.ElapsedMilliseconds} ms";
            var u = Encoding.ASCII.GetBytes(user); var p = Encoding.ASCII.GetBytes(password);
            await s.WriteAsync(new byte[] { 5, 1, 2 }, cts.Token); if ((await ReadAsync(s, 2, cts.Token))[1] != 2) return new("SOCKS: the relay rejected the authentication method", false, -1);
            await s.WriteAsync(new[] { (byte)1, (byte)u.Length }.Concat(u).Concat(new[] { (byte)p.Length }).Concat(p).ToArray(), cts.Token);
            if ((await ReadAsync(s, 2, cts.Token))[1] != 0) return new("SOCKS: the relay rejected the credentials", false, -1);
            var h = Encoding.ASCII.GetBytes(host);
            await s.WriteAsync(new byte[] { 5, 1, 0, 3, (byte)h.Length }.Concat(h).Concat(new byte[] { 1, 0xBB }).ToArray(), cts.Token);
            var head = await ReadAsync(s, 4, cts.Token); if (head[1] != 0) return new($"SOCKS CONNECT rejected (reply {head[1]})", false, -1);
            await ReadAsync(s, head[3] switch { 1 => 4, 4 => 16, _ => (await ReadAsync(s, 1, cts.Token))[0] } + 2, cts.Token);
            acceptedMs = clock.ElapsedMilliseconds; step = "TLS"; taken?.Invoke(); if (afterAccept is { } more) cts.CancelAfter(more);
            // the handshake under the same limit and cancellation as every other step: without the token a server that stalled the TLS held the probe past its 4 s and a Stop press waited for it
            // (field journal 2026-12-04: «стоп: замок взят (6833 мс)» during a NaiveProxy start)
            using var tls = new System.Net.Security.SslStream(s, false); await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = host, CertificateChainPolicy = ChainPolicy() }, cts.Token); step = $"HTTP, TLS done at {clock.ElapsedMilliseconds} ms";
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"), cts.Token);
            var status = new byte[5]; int got = 0; while (got < 5) { int n = await tls.ReadAsync(status.AsMemory(got), cts.Token); if (n == 0) break; got += n; }
            return new(got == 5 && Encoding.ASCII.GetString(status) == "HTTP/" ? null : "HTTPS endpoint returned no HTTP response", true, acceptedMs);
        }
        catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            var why = e is OperationCanceledException ? $"no answer in {clock.Elapsed.TotalSeconds:0} s" : $"{e.GetType().Name}: {e.Message}";
            return new(acceptedMs >= 0 ? $"{why} (the server took the stream in {acceptedMs} ms, the site did not answer; {step})" : $"{why} ({step})", acceptedMs >= 0, acceptedMs);
        }
    }

    /// The certificate is checked in full, but Windows may not go to the network for a missing one in the middle of the check: that download blocks, does not hear the cancellation and would run outside the tunnel or through the line under test.
    static System.Security.Cryptography.X509Certificates.X509ChainPolicy ChainPolicy() => new() { DisableCertificateDownloads = true, RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck };

    static async Task<byte[]> ReadAsync(NetworkStream s, int count, CancellationToken ct)
    {
        var buf = new byte[count]; int got = 0;
        while (got < count) { int n = await s.ReadAsync(buf.AsMemory(got), ct); if (n == 0) throw new IOException("relay closed the connection"); got += n; }
        return buf;
    }
}
