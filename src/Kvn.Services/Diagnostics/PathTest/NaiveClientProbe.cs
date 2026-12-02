using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kvn.Cores;
using Kvn.Import;
namespace Kvn.Services.Diagnostics.PathTest;

/// The «real client» step: the same stock `naive.exe` as in the connection, started from the config of the SAME function the connection uses (`NaiveKey.HelperConfig`).
///
/// The credentials are DUMMY and random for every attempt: the real login and password never get here and cannot get into the log. A working server answers the dummy login with an HTTP error; for the test that is
/// a success: the tunnel with the real look of the client came up.
///
/// A known difference from the running client, written into the log: the app may pin the server address (trusted DoH, `host-resolver-rules`); here naive resolves the name itself. TLS, and with it the fingerprint, is naive's in both.
public sealed class NaiveClientProbe(string? executable, JobObject job, TimeSpan? deadline = null, string? runtimeDirectory = null)
{
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10), ListenWait = TimeSpan.FromSeconds(3), OutputGrace = TimeSpan.FromMilliseconds(400);
    static readonly Regex ErrorToken = new("ERR_[A-Z0-9_]+", RegexOptions.Compiled);
    static readonly HashSet<string> Harmless = new() { "ERR_SOCKS_CONNECTION_FAILED" };   // noise of the client's own readiness check, not a verdict about the server

    /// What the client said -> the outcome. A pure function, checked on real captured lines.
    public static (PathOutcome Outcome, string Detail) Classify(int? socksReply, IReadOnlyList<string> lines)
    {
        var token = lines.SelectMany(l => ErrorToken.Matches(l).Select(m => m.Value)).FirstOrDefault(t => !Harmless.Contains(t));
        if (token is not null)
            return token switch
            {
                "ERR_TIMED_OUT" or "ERR_CONNECTION_TIMED_OUT" => (PathOutcome.Silent, token),
                "ERR_CONNECTION_RESET" => (PathOutcome.Reset, token),
                "ERR_CONNECTION_CLOSED" or "ERR_EMPTY_RESPONSE" => (PathOutcome.Closed, token),
                "ERR_CONNECTION_REFUSED" => (PathOutcome.Refused, token),
                "ERR_NAME_NOT_RESOLVED" or "ERR_NAME_RESOLUTION_FAILED" => (PathOutcome.DnsFailed, token),
                "ERR_ADDRESS_UNREACHABLE" or "ERR_INTERNET_DISCONNECTED" or "ERR_NETWORK_CHANGED" => (PathOutcome.Unreachable, token),
                // the server answered the dummy login
                "ERR_PROXY_AUTH_REQUESTED" or "ERR_PROXY_AUTH_UNSUPPORTED" or "ERR_TUNNEL_CONNECTION_FAILED" or "ERR_PROXY_CERTIFICATE_INVALID" or "ERR_UNEXPECTED_PROXY_AUTH" => (PathOutcome.TunnelUp, token),
                _ when token.StartsWith("ERR_SSL_") || token.StartsWith("ERR_CERT_") => (PathOutcome.Alert, token),
                _ => (PathOutcome.Closed, token),
            };
        if (socksReply == 0) return (PathOutcome.TunnelUp, "socks_ok");
        // an answer without a known error code proves nothing: it is not promoted to a success
        if (socksReply is { } code) return (PathOutcome.Closed, $"socks_reply={code}_no_error_token");
        return (PathOutcome.Silent, "no_answer_before_deadline");
    }

    static string RandomToken(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    static string RandomHex(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

    /// SOCKS5 with a login, one CONNECT; returns the reply code or null when no answer came.
    static async Task<int?> SocksConnectAsync(int port, string user, string password, string host, int targetPort, TimeSpan budget, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(budget < TimeSpan.FromMilliseconds(500) ? TimeSpan.FromMilliseconds(500) : budget);
            using var client = new TcpClient { NoDelay = true }; await client.ConnectAsync(IPAddress.Loopback, port, limit.Token);
            var stream = client.GetStream(); var buffer = new byte[2];
            async Task<bool> ReadAsync(int n) { int got = 0; while (got < n) { int r = await stream.ReadAsync(buffer.AsMemory(got, n - got), limit.Token); if (r == 0) return false; got += r; } return true; }
            await stream.WriteAsync(new byte[] { 5, 1, 2 }, limit.Token);
            if (!await ReadAsync(2) || buffer[0] != 5 || buffer[1] != 2) return null;
            byte[] u = System.Text.Encoding.UTF8.GetBytes(user), p = System.Text.Encoding.UTF8.GetBytes(password);
            await stream.WriteAsync(new byte[] { 1, (byte)u.Length }.Concat(u).Concat(new[] { (byte)p.Length }).Concat(p).ToArray(), limit.Token);
            if (!await ReadAsync(2) || buffer[1] != 0) return null;
            var name = System.Text.Encoding.ASCII.GetBytes(host);
            await stream.WriteAsync(new byte[] { 5, 1, 0, 3, (byte)name.Length }.Concat(name).Concat(new[] { (byte)(targetPort >> 8), (byte)(targetPort & 255) }).ToArray(), limit.Token);
            return await ReadAsync(2) ? buffer[1] : null;
        }
        catch (Exception e) when (e is OperationCanceledException && !ct.IsCancellationRequested || e is IOException or SocketException) { return null; }
    }

    public async Task<PathAttempt> AttemptAsync(PathTarget target, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew(); double started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        PathAttempt Done(PathOutcome outcome, string detail = "") => new(PathStep.RealClient, outcome, (int)clock.ElapsedMilliseconds, detail, started);
        if (executable is null || !File.Exists(executable)) return Done(PathOutcome.NotRun, "client_binary_missing");

        string listenUser = RandomHex(8), listenPass = RandomHex(16); int port = FreePort();
        var key = new NaiveKey(RandomHex(8), RandomToken(32), target.Host, target.Port, 1, "");
        var config = key.HelperConfig(port, listenUser, listenPass); config.TryAdd("log", "");   // an empty path = the console, as in the connection
        var directory = runtimeDirectory ?? Path.GetTempPath(); Directory.CreateDirectory(directory);
        var configPath = Path.Combine(directory, "path_test_naive_" + RandomHex(6) + ".json");
        await File.WriteAllTextAsync(configPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = false }), ct);
        var redactor = new SecretRedactor(); foreach (var hidden in new[] { key.ClientId, key.Secret, listenUser, listenPass }) redactor.Add(hidden);
        ManagedProcess process;
        try { process = ManagedProcess.Start("naive-path-test", executable, new[] { configPath }, Path.GetDirectoryName(executable)!, job, redactor); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { TryDelete(configPath); return Done(PathOutcome.NotRun, "client_start_failed:" + e.GetType().Name); }
        try
        {
            if (!await WaitListeningAsync(port, process, ct)) return Done(PathOutcome.NotRun, "client_not_listening");
            var left = (deadline ?? Deadline) - clock.Elapsed;
            var reply = await SocksConnectAsync(port, listenUser, listenPass, "example.com", 443, left, ct);
            await Task.Delay(OutputGrace, ct);   // the error line of the client may come just after the SOCKS reply
            var (outcome, detail) = Classify(reply, process.Log.Tail(200));
            return Done(outcome, detail);
        }
        finally
        {
            // the config with the made-up secret leaves the disk at once: naive has read it
            TryDelete(configPath); await process.DisposeAsync();
        }
    }

    static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    static async Task<bool> WaitListeningAsync(int port, ManagedProcess process, CancellationToken ct)
    {
        var until = DateTime.UtcNow + ListenWait;
        while (DateTime.UtcNow < until)
        {
            if (process.Exited.IsCompleted) return false;
            try { using var c = new TcpClient(); using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(200); await c.ConnectAsync(IPAddress.Loopback, port, limit.Token); return true; }
            catch (Exception e) when (e is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { await Task.Delay(50, ct); }
        }
        return false;
    }
}
