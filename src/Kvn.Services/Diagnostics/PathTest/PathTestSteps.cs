using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
namespace Kvn.Services.Diagnostics.PathTest;

/// The plain steps: DNS, TCP and the platform TLS stack as a CONTROL (a different real stack than the client's). No hello of its own is built: the .NET SslStream is used as it is.
public static class PathTestSteps
{
    public static readonly TimeSpan DnsTimeout = TimeSpan.FromSeconds(5), TcpTimeout = TimeSpan.FromSeconds(5), TlsTimeout = TimeSpan.FromSeconds(6);

    static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    static PathAttempt Done(PathStep step, PathOutcome outcome, Stopwatch clock, double started, string detail = "") => new(step, outcome, (int)clock.ElapsedMilliseconds, detail, started);

    public static async Task<PathAttempt> DnsAsync(string host, CancellationToken ct, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew(); double started = Now();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeout ?? DnsTimeout);
        try
        {
            var answers = await Dns.GetHostAddressesAsync(host, limit.Token);
            return Done(PathStep.Dns, answers.Length > 0 ? PathOutcome.Ok : PathOutcome.DnsFailed, clock, started, answers.Length > 0 ? $"answers={answers.Distinct().Count()}" : "no_answers");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Done(PathStep.Dns, PathOutcome.DnsFailed, clock, started, "timeout"); }
        catch (SocketException e) { return Done(PathStep.Dns, PathOutcome.DnsFailed, clock, started, e.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData ? "unknown_host" : e.SocketErrorCode.ToString()); }
    }

    public static PathOutcome ClassifyConnect(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => PathOutcome.Timeout,
        SocketException { SocketErrorCode: SocketError.TimedOut } => PathOutcome.Timeout,
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => PathOutcome.Refused,
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } => PathOutcome.DnsFailed,
        _ => PathOutcome.Unreachable,
    };

    public static async Task<PathAttempt> TcpAsync(string host, int port, CancellationToken ct, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew(); double started = Now();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeout ?? TcpTimeout);
        try
        {
            using var client = new TcpClient(); await client.ConnectAsync(host, port, limit.Token);
            return Done(PathStep.Tcp, PathOutcome.Ok, clock, started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Done(PathStep.Tcp, PathOutcome.Timeout, clock, started, "timeout"); }
        catch (Exception e) when (e is SocketException or IOException) { return Done(PathStep.Tcp, ClassifyConnect(e), clock, started, e.GetType().Name); }
    }

    /// Only a real alert or a seen certificate counts as an answer: a plain cut handshake is NOT one. `certificateSeen`: the server sent its certificate (the handshake went as far as that).
    public static (PathOutcome Outcome, string Detail) ClassifyTls(Exception error, bool certificateSeen)
    {
        if (certificateSeen && error is AuthenticationException) return (PathOutcome.Alert, "server_certificate_seen");
        string message = (error.Message + " " + error.InnerException?.Message).ToLowerInvariant();
        if (error is OperationCanceledException or TimeoutException) return (PathOutcome.Silent, "no_answer");
        if (error is SocketException { SocketErrorCode: SocketError.ConnectionRefused } || error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) return (PathOutcome.Refused, "tcp");
        // Windows: a server that accepts and at once closes gives «connection aborted» (10053): a cut, not «unreachable».
        if (HasSocketError(error, SocketError.ConnectionReset, SocketError.ConnectionAborted, SocketError.Shutdown) || message.Contains("reset")) return (PathOutcome.Reset, "connection_reset");
        if (message.Contains("alert")) return (PathOutcome.Alert, "tls_alert");
        if (error is IOException || message.Contains("eof") || message.Contains("closed") || message.Contains("terminated") || message.Contains("0 bytes")) return (PathOutcome.Closed, "closed_before_server_hello");
        if (error is AuthenticationException) return (PathOutcome.Closed, "handshake_error");
        if (error is SocketException) return (ClassifyConnect(error), "tcp");
        return (PathOutcome.Closed, error.GetType().Name);
    }

    static bool HasSocketError(Exception error, params SocketError[] codes)
    {
        for (var e = error; e is not null; e = e.InnerException) if (e is SocketException s && codes.Contains(s.SocketErrorCode)) return true;
        return false;
    }

    public static async Task<PathAttempt> PlatformTlsAsync(string host, int port, CancellationToken ct, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew(); double started = Now(); bool certificateSeen = false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeout ?? TlsTimeout);
        try
        {
            using var client = new TcpClient(); await client.ConnectAsync(host, port, limit.Token);
            using var tls = new SslStream(client.GetStream(), false, (_, _, _, errors) => { certificateSeen = true; return errors == SslPolicyErrors.None; });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, limit.Token);
            return Done(PathStep.PlatformTls, PathOutcome.HandshakeOk, clock, started, $"protocol={tls.SslProtocol}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { var (outcome, detail) = ClassifyTls(e, certificateSeen); return Done(PathStep.PlatformTls, outcome, clock, started, detail); }
    }
}
