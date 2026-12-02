namespace Kvn.Services.Diagnostics.PathTest;

// «Проверить соединение» (owner order 2026-11-29): the C# port of the Python module (xray_fluent/diagnostics/path_test, windows a06dd17) and of the Android one. The identifiers below go into the log and are the same
// on every platform: the file is handed from person to person, so keep them stable. Type names carry the `Path` prefix: `Kvn.Cores.PathProbe/PathResult` (the per-family check of one server) is another feature.

public enum PathStep { Dns, Tcp, PlatformTls, RealClient }

/// What came back. Names go into the log and equal the Android ones.
public enum PathOutcome { Ok, HandshakeOk, TunnelUp, Alert, Silent, Reset, Closed, Timeout, Refused, Unreachable, DnsFailed, NotRun }

public enum PathVerdict { Ok, DnsFailed, TcpBlocked, SilentAfterTcp, ResetAfterTcp, Intermittent, FingerprintDependent, ControlAlsoFails, NotRun }

public static class PathNames
{
    public static string Ident(this PathStep step) => step switch { PathStep.Dns => "dns", PathStep.Tcp => "tcp", PathStep.PlatformTls => "platform_tls", _ => "real_client" };

    public static string Ident(this PathOutcome outcome) => outcome switch
    {
        PathOutcome.Ok => "ok", PathOutcome.HandshakeOk => "handshake_ok", PathOutcome.TunnelUp => "tunnel_up", PathOutcome.Alert => "alert", PathOutcome.Silent => "silent", PathOutcome.Reset => "reset",
        PathOutcome.Closed => "closed", PathOutcome.Timeout => "timeout", PathOutcome.Refused => "refused", PathOutcome.Unreachable => "unreachable", PathOutcome.DnsFailed => "dns_failed", _ => "not_run",
    };

    /// The server answered something: a handshake, a certificate, a TLS alert, or the HTTP error to the dummy login. A generic handshake failure is never an answer.
    public static bool Answered(this PathOutcome outcome) => outcome is PathOutcome.Ok or PathOutcome.HandshakeOk or PathOutcome.TunnelUp or PathOutcome.Alert;

    public static string Ident(this PathVerdict verdict) => verdict switch
    {
        PathVerdict.Ok => "ok", PathVerdict.DnsFailed => "dns_failed", PathVerdict.TcpBlocked => "tcp_blocked", PathVerdict.SilentAfterTcp => "silent_after_tcp", PathVerdict.ResetAfterTcp => "reset_after_tcp",
        PathVerdict.Intermittent => "intermittent", PathVerdict.FingerprintDependent => "fingerprint_dependent", PathVerdict.ControlAlsoFails => "control_also_fails", _ => "not_run",
    };

    /// The plain-language line under every verdict of the log (English, as in the Android and Python logs: the reader of the file is a person or an AI helper).
    public static string Plain(this PathVerdict verdict) => verdict switch
    {
        PathVerdict.Ok => "The connection reaches the server and the client's own handshake is answered.",
        PathVerdict.DnsFailed => "The name does not resolve on this network.",
        PathVerdict.TcpBlocked => "TCP to the server never opens: the network or the server drops the connection.",
        PathVerdict.SilentAfterTcp => "TCP opens but nothing answers the handshake. The server's front is silent, or something on the path drops the hello.",
        PathVerdict.ResetAfterTcp => "TCP opens and the handshake is cut with a reset or a close: something on the path interferes.",
        PathVerdict.Intermittent => "Only some attempts are answered: an overloaded server or an unstable path, not a fixed rule.",
        PathVerdict.FingerprintDependent => "The platform TLS stack is answered but the real client is not (or the reverse): the look of the client's hello matters on this path.",
        PathVerdict.ControlAlsoFails => "The control host fails too: the network on this device is the problem, not this server.",
        _ => "The real-client step did not run for this server (only naive is covered in this release, or the client could not start), so only DNS and TCP are reliable here.",
    };
}

/// One measurement. `Detail` is short and machine-like, without secrets and addresses (`bytes=517`, `ERR_TIMED_OUT`). `At` is unix seconds.
public sealed record PathAttempt(PathStep Step, PathOutcome Outcome, int Millis, string Detail = "", double At = 0);

/// `Ref` is the stable mask of the server (the same as in the diagnostics archive); `Kind` is the scheme of the node: only naive has the real-client step.
public sealed record PathTarget(string Ref, string Host, int Port, bool Control = false, string Kind = "");

public sealed record PathTargetResult(PathTarget Target, IReadOnlyList<PathAttempt> Attempts);

/// `RealAnswered` is -1 when the real-client step did not run.
public sealed record PathHostVerdict(PathTarget Target, PathVerdict Verdict, int RealAnswered, int RealTotal, int PlatformAnswered, int PlatformTotal);

public sealed record PathEnvironment(string AppName, string AppVersion, double StartedAt, string TimeZone, string NetworkType, bool VpnActive, string ClientBinary, IReadOnlyList<string> Notes);
