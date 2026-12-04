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
            var h = Encoding.ASCII.GetBytes(host);
            await s.WriteAsync(new byte[] { 5, 1, 0, 3, (byte)h.Length }.Concat(h).Concat(new[] { (byte)(port >> 8), (byte)port }).ToArray(), cts.Token);
            return (await ReadAsync(s, 2, cts.Token))[1] == 0;
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    /// One HTTPS request through the relay (`HEAD path`), proving a real egress: SOCKS5 CONNECT by domain name (the far side resolves it), TLS to that name,
    /// an HTTP status line back. Returns null on success, otherwise the reason (never longer than `timeout` in total).
    public static async Task<string?> HttpsAsync(int relayPort, string user, string password, string host, string path, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        try
        {
            using var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", relayPort, cts.Token); var s = c.GetStream();
            var u = Encoding.ASCII.GetBytes(user); var p = Encoding.ASCII.GetBytes(password);
            await s.WriteAsync(new byte[] { 5, 1, 2 }, cts.Token); if ((await ReadAsync(s, 2, cts.Token))[1] != 2) return "SOCKS: the relay rejected the authentication method";
            await s.WriteAsync(new[] { (byte)1, (byte)u.Length }.Concat(u).Concat(new[] { (byte)p.Length }).Concat(p).ToArray(), cts.Token);
            if ((await ReadAsync(s, 2, cts.Token))[1] != 0) return "SOCKS: the relay rejected the credentials";
            var h = Encoding.ASCII.GetBytes(host);
            await s.WriteAsync(new byte[] { 5, 1, 0, 3, (byte)h.Length }.Concat(h).Concat(new byte[] { 1, 0xBB }).ToArray(), cts.Token);
            var head = await ReadAsync(s, 4, cts.Token); if (head[1] != 0) return $"SOCKS CONNECT rejected (reply {head[1]})";
            await ReadAsync(s, head[3] switch { 1 => 4, 4 => 16, _ => (await ReadAsync(s, 1, cts.Token))[0] } + 2, cts.Token);
            // the handshake under the same limit and cancellation as every other step: without the token a server that stalled the TLS held the probe past its 4 s and a Stop press waited for it
            // (field journal 2026-12-04: «стоп: замок взят (6833 мс)» during a NaiveProxy start)
            using var tls = new System.Net.Security.SslStream(s, false); await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
            await tls.WriteAsync(Encoding.ASCII.GetBytes($"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"), cts.Token);
            var status = new byte[5]; int got = 0; while (got < 5) { int n = await tls.ReadAsync(status.AsMemory(got), cts.Token); if (n == 0) break; got += n; }
            return got == 5 && Encoding.ASCII.GetString(status) == "HTTP/" ? null : "HTTPS endpoint returned no HTTP response";
        }
        catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException && !ct.IsCancellationRequested)
        { return e is OperationCanceledException ? $"no answer in {timeout.TotalSeconds:0} s" : $"{e.GetType().Name}: {e.Message}"; }
    }

    static async Task<byte[]> ReadAsync(NetworkStream s, int count, CancellationToken ct)
    {
        var buf = new byte[count]; int got = 0;
        while (got < count) { int n = await s.ReadAsync(buf.AsMemory(got), ct); if (n == 0) throw new IOException("relay closed the connection"); got += n; }
        return buf;
    }
}
