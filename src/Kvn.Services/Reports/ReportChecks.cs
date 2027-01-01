using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// One probe's raw result (port of `client_reports/checks.py`, schema 3, vpnbot «schema 3 live» 2026-11-19): what came back (`R`), how long it took (`Ms`), for a flow probe how many bytes it read (`B`), for the system DNS whether its
/// answer overlaps our DoH (`Same`). The app keeps no rule and no text (owner 2026-11-19: analytics live in vpnbot, the apps are open source): it names each probe by its wire name and vpnbot judges.
public sealed record Check(string R, long Ms, long? B = null, bool? Same = null);

public static class ReportChecks
{
    /// The app's own health check through the tunnel (vpnbot 2026-11-20): sent on a failure with no core code where the check got no data (on since vpnbot «health live» 2026-11-20).
    public const string Health = "health"; public const bool HealthLive = true;
    /// The WARP entry hop's start (owner 2026-11-25): the app's own account registration and whether the hop's tunnel came up. Off until vpnbot admits the two names: a report with an unknown probe is refused whole.
    public const string WarpRegister = "warp_register", WarpTunnel = "warp_tunnel"; public const bool WarpLive = false;
    /// Reports v4 (owner order 2026-12-03 via the vpnbot coordinator: «show at what level the problem is, and whether it is the server's side or the user's»; fields agreed with the vpnbot reports chat the same evening): the probes
    /// `tunnel_c` (a second network through the tunnel) and `tunnel_dns` (one query through the core's own resolver), and the record fields `key_fp`, `ip_family`, `prev_report_id`, `core_err`. Off until vpnbot's ingest admits all six in one
    /// release: a report with an unknown probe or field is refused whole. A property, not a constant, so the tests can prove the live shape.
    public static bool V4Live { get; set; }
    /// Client-reports schema 5 (`shared_devices`, the phones that use this PC; agreed with the intake 2026-12-17): the intake took it live 17.12 18:20 MSK (0cb263779953) and a real run turns this on with V4Live. A report with the field before
    /// that is refused whole, so the field is never built while this is false.
    public static bool SharedDevicesLive { get; set; }
    /// Client-reports schema 6 = 5 plus the optional `phase` (`LineFacts.Phase`), agreed with the intake 2026-12-23; it took them live the same day 19:20 MSK (5bbe12e4eeaa) and a real run turns this on with V4Live. Schemas 3 to 5 go on refusing the field, and one refused record refuses the whole batch.
    public static bool PhaseLive { get; set; }
    /// Client-reports schema 7: the object `attempt` (`AttemptBlock`), live at the intake since 2026-12-30 01:19 MSK. Same flag as Android `attemptLive`.
    public static bool AttemptLive { get; set; }
    /// Client-reports schema 9: the steps of the first connection in `attempt` (`EntrySteps`, agreed 2027-01-01). Live at the intake since 2027-01-01 11:22 MSK; a real run turns this on. Same flag as Android `entryStepsLive`.
    public static bool EntryStepsLive { get; set; }
    /// `zero_down` records (destination networks the line cannot reach, owner 2026-12-17): the intake took them live 18.12 00:46 MSK (656c0d43); a real run turns this on with V4Live. An unknown kind refuses the whole batch.
    public static bool ZeroDownLive { get; set; }
    /// `video_nodes` records (speed and answers of the YouTube cache nodes, owner 2026-12-25), fields agreed with the intake the same day; a batch of its own, so a refusal costs nothing else. A real run turns this on with V4Live.
    public static bool VideoNodesLive { get; set; }
    /// `udp_hour` records and schema 4 of a failed subscription (both agreed 2026-12-29). Off until the intake says it takes them: an unknown kind is refused. Same flags as Android.
    public static bool UdpHourLive { get; set; }
    public static bool SubscriptionNamesLive { get; set; }
    /// `line_pauses` records (the short breaks of a line, agreed 2026-12-31). Off until the intake says it takes them. Same flag as Android `linePausesLive`.
    public static bool LinePausesLive { get; set; }
    /// `foreign_connected` records (a server of the person's own that worked: protocol and version only, owner 2026-12-26). Off until the intake says it takes them. Same flag as Android `foreignConnectedLive`.
    public static bool ForeignConnectedLive { get; set; }
    /// `complaint` records and `GET /v1/lines` (owner 2026-12-25): the button, the marks and both requests stay out until the intake says both are live. Same flag as Android `lineMarksLive`.
    public static bool LineMarksLive { get; set; }
    public const string TunnelC = "tunnel_c", TunnelDns = "tunnel_dns";
    static readonly string[] BaseProbes = new[] { "control_front", "control_neutral", "dns_system", "dns_doh", "tcp_preflight", "tcp_target", "tcp_443", "tls_real", "tls_neutral", "tls_front", "quic_neutral", "quic_target", "tunnel_a", "tunnel_b", "direct_a", "direct_b", "flow" }
        .Concat(HealthLive ? new[] { Health } : Array.Empty<string>()).Concat(WarpLive ? new[] { WarpRegister, WarpTunnel } : Array.Empty<string>()).ToArray();
    static readonly string[] LiveProbes = BaseProbes.Concat(new[] { TunnelC, TunnelDns }).ToArray();
    public static string[] Probes => V4Live ? LiveProbes : BaseProbes;
    /// Probes that move data: only they may carry `b`.
    public static readonly HashSet<string> FlowProbes = new() { "tunnel_a", "tunnel_b", TunnelC, "direct_a", "direct_b", "flow" };
    public static readonly HashSet<string> DnsProbes = new() { "dns_system", "dns_doh", TunnelDns };
    /// `core_err`: the core's own error class for the failed flow (the agreed closed set; any other value is refused by vpnbot).
    public static readonly HashSet<string> CoreErrs = new() { "eof", "reset", "timeout", "refused", "tls", "dns", "auth", "closed", "other" };
    public static readonly HashSet<string> IpFamilies = new() { "v4", "v6" };
    public const string Answered = "answered", Timeout = "timeout", Reset = "reset", Refused = "refused", Unknown = "unknown", NxDomain = "nxdomain";   // reset: RST or EOF after the connection was up; refused: RST to SYN
    public static readonly string[] Results = { Answered, Timeout, Reset, Refused, Unknown };
    public const long MaxCheckMs = 60_000, MaxCheckBytes = 1_000_000_000;
    public static readonly string[] Carriers = { "tcp", "udp" };
    public const string NetworkLost = "NETWORK_LOST";
    static readonly Regex CoreCode = new("^(TARGET|LOCAL)_[A-Z0-9_]{1,48}$", RegexOptions.Compiled);

    static bool Whole(long? value, long high) => value is >= 0 && value <= high;

    public static bool IsValidCheck(string probe, Check check)
    {
        if (!Probes.Contains(probe)) return false;
        var allowed = Results.Concat(DnsProbes.Contains(probe) ? new[] { NxDomain } : Array.Empty<string>());
        if (!allowed.Contains(check.R) || !Whole(check.Ms, MaxCheckMs)) return false;
        if (check.B is not null && (!FlowProbes.Contains(probe) || !Whole(check.B, MaxCheckBytes))) return false;
        if (check.Same is not null && (probe != "dns_system" || check.R != Answered)) return false;
        return true;
    }

    public static bool AreValidChecks(IEnumerable<(string Probe, Check Check)> checks)
    {
        var items = checks.ToList(); return items.Select(i => i.Probe).Distinct().Count() == items.Count && items.All(i => IsValidCheck(i.Probe, i.Check));
    }

    /// The checks in the contract's order, invalid ones left out (a bad probe never loses the report).
    public static List<(string, Check)> Ordered(IReadOnlyDictionary<string, Check> checks) => Probes.Where(p => checks.ContainsKey(p) && IsValidCheck(p, checks[p])).Select(p => (p, checks[p])).ToList();

    public static long ClampMs(double value) => Math.Max(0, Math.Min((long)value, MaxCheckMs));

    /// The core's own code as the contract admits it, or "" (CORE_UNCLASSIFIED, TRANSITION_* ... are not codes of the server path: they are left out rather than refusing the report).
    public static string CoreCodeOf(string? value) { var text = (value ?? "").Trim(); return text == NetworkLost || CoreCode.IsMatch(text) ? text : ""; }

    public static bool IsUdpScheme(string? scheme) => UdpSchemes.Contains((scheme ?? "").ToLowerInvariant());
    static readonly HashSet<string> UdpSchemes = new() { "hysteria2", "hy2", "hysteria", "tuic", "wireguard", "wg", "awg", "amneziawg" }, UdpTransports = new() { "quic", "kcp", "mkcp", "udp" };

    /// What the core's first hop to the server runs over: UDP for QUIC-based and WireGuard lines, mKCP and QUIC transports, XHTTP over HTTP/3; TCP for everything else.
    public static string CarrierOf(string? scheme, string? transport = null, IEnumerable<string>? alpn = null)
    {
        if (UdpSchemes.Contains((scheme ?? "").ToLowerInvariant())) return "udp"; var kind = (transport ?? "").ToLowerInvariant();
        if (UdpTransports.Contains(kind)) return "udp";
        if (kind == "xhttp" && (alpn ?? Array.Empty<string>()).Select(a => a.ToLowerInvariant()).SequenceEqual(new[] { "h3" })) return "udp";
        return "tcp";
    }
}
