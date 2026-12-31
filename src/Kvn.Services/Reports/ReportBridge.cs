using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Cores;
namespace Kvn.Services.Reports;

/// What a connect attempt looked like when it ended (the facts the reporter turns into a report).
/// `ErrorKind`: the session's own failure kind (`SessionException.Kind`, e.g. "ProbeFailed": the core came up and the check through it failed).
public sealed record ConnectAttempt(StoredServer Server, TunnelMode Mode, bool Succeeded, bool Cancelled, string? ErrorMessage, long ElapsedMs, long StartedAtMs, int Number, Relay? Relay, int HttpPort, string ErrorKind = "")
{
    /// Who began it and how long the line was given (`AttemptBlock`).
    public string Trigger { get; init; } = ""; public long? LimitMs { get; init; } public long? EntryAnswerMs { get; init; } public long? FirstDataMs { get; init; }
    /// For a line whose own check comes after the start (VLESS): asked when that check has ended (`ConnectionSession.AskEntryAsync`).
    public Func<Task<(long? AnswerMs, long SinceMs)?>>? Entry { get; init; }
}

/// Whether this build may report to the service. The reports go to a production service (vpnbot's ingest). Owner decision 2026-11-28: Dev builds report too. The switch stays a constant (not a setting) so a test or tool build can turn it off in one place;
/// `persist` is false in tests and tools, which never write or send.
public static class ReportsPolicy
{
    public const bool SendsFromDevBuilds = true;
    public static bool Enabled(bool persist) => persist && SendsFromDevBuilds;
}

/// The glue between the app and the reporter (ports of `server_ref_for`, `probe_target_for`, `core_versions` of `client_reports/reporter.py`): a stored server becomes its catalogue reference and a path-check target, an ended connect attempt becomes the
/// reporter's facts.
public static class ReportBridge
{
    static readonly Regex VersionNumber = new(@"v?(\d+\.\d+\.\d+[0-9A-Za-z.+_-]*)", RegexOptions.Compiled);

    /// The catalogue server a node of the service's own subscription names; null otherwise.
    public static ServerRef? ServerRefFor(StoredServer node, IEnumerable<StoredSubscription> subscriptions)
    {
        if (node.WasLine is { } was) return was;   // a row of the running connection that a refresh replaced: the server it was
        if (node.SubscriptionId.Length == 0) return null; var sub = subscriptions.FirstOrDefault(s => s.Id == node.SubscriptionId); if (sub is null || !sub.Service) return null;
        if (!sub.ServerIds.TryGetValue(node.ProviderName, out var entry)) return null;
        // a product the scheme map knows must fit the line's scheme; a product the app has never seen is taken as the header names it (vpnbot checks it at ingest, so a new product reports with no release)
        return !ReportContract.MappedProducts.Contains(entry.Product) || ReportContract.ProductsForScheme(node.Scheme).Contains(entry.Product) ? entry : null;
    }

    /// The server of a node as a path-check target: address, port, TLS name, whether TLS, whether UDP.
    public static ProbeTarget? ProbeTargetFor(StoredServer node)
    {
        var host = (node.Server ?? "").Trim(); int port = node.Port; if (host.Length == 0 || port is <= 0 or >= 65536) return null;
        var scheme = (node.Scheme ?? "").ToLowerInvariant(); bool udp = ReportChecks.IsUdpScheme(scheme);
        JsonObject outbound; try { outbound = JsonNode.Parse(node.OutboundJson) as JsonObject ?? new JsonObject(); } catch (System.Text.Json.JsonException) { outbound = new JsonObject(); }
        var stream = outbound["streamSettings"] as JsonObject ?? new JsonObject(); var security = (stream["security"]?.ToString() ?? "").ToLowerInvariant(); string? name = null;
        foreach (var key in new[] { "realitySettings", "tlsSettings" }) if (stream[key] is JsonObject s && (s["serverName"]?.ToString() ?? "").Trim().Length > 0) { name = s["serverName"]!.ToString().Trim(); break; }
        if (name is null && outbound["tls"] is JsonObject tls) { var n = (tls["server_name"]?.ToString() ?? "").Trim(); name = n.Length > 0 ? n : null; }
        bool quic = new[] { "hysteria2", "hy2", "hysteria", "tuic" }.Contains(scheme); var network = (stream["network"]?.ToString() ?? "").ToLowerInvariant(); var alpn = (stream["tlsSettings"] as JsonObject)?["alpn"] is JsonArray a ? a.Select(x => x?.ToString() ?? "").ToList() : new List<string>();
        var transport = quic ? "quic" : udp ? "udp" : network.Length > 0 ? network : "tcp"; var reportSecurity = quic ? "tls" : security.Length > 0 ? security : "none";
        // Hysteria/TUIC carry TLS over QUIC: there is no TCP TLS step for them
        return new ProbeTarget(host, port, name, !udp && security is "tls" or "reality", udp, scheme == "hy2" ? "hysteria2" : scheme, transport, reportSecurity, ReportChecks.CarrierOf(scheme, network, alpn));
    }

    /// OS and core versions for the report, asked once per app run (each core answers `version`).
    public static IReadOnlyList<(string, string)> CoreVersions(string coreDirectory)
    {
        var found = new List<(string, string)>();
        try
        {
            var os = ReportContract.ShortVersion($"{Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Minor}.{Environment.OSVersion.Version.Build}"); if (os is not null) found.Add(("os", os));
            foreach (var (key, file) in new[] { ("xray", "xray.exe"), ("singbox", "sing-box.exe"), ("hysteria", "hysteria.exe") })
            {
                var text = RunVersion(Path.Combine(coreDirectory, file)); var m = VersionNumber.Match(text); var value = m.Success ? ReportContract.ShortVersion(m.Groups[1].Value) : null; if (value is not null) found.Add((key, value));
            }
        }
        catch (Exception) { }
        return found;
    }

    static string RunVersion(string exe)
    {
        if (!File.Exists(exe)) return "";
        try
        {
            var psi = new ProcessStartInfo(exe, "version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true }; using var p = Process.Start(psi); if (p is null) return "";
            var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(5000)) { try { p.Kill(true); } catch (InvalidOperationException) { } return ""; }
            return output.Result + "\n" + error.Result;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return ""; }
    }

    /// The key's fingerprint of a stored line. A NaiveProxy outbound carries no credentials (it is safe to export); its key is the link's own client id and secret, «user:pass» as on Android
    /// (vpnbot 2026-12-04: key_fp was missing on every Windows NaiveProxy row).
    public static string KeyFingerprintOf(StoredServer s)
    {
        if (s.Scheme.StartsWith("naive", StringComparison.OrdinalIgnoreCase)) { try { var k = Kvn.Import.NaiveKey.Parse(s.Link); return KeyFingerprint.Of($"{k.ClientId}:{k.Secret}"); } catch (Exception) { return ""; } }
        return KeyFingerprint.ForNode(s.OutboundJson);
    }

    /// A server that died in a RUNNING session (owner 2026-12-22: «отправлять отчёт, чтобы впн проект видел, что сервер не работает»): until then only a failed START was reported, so a line that broke under a working connection was
    /// never seen by the service. It goes as a failed attempt on that line with the place where the server's own check ended; the reporter's path check then compares the real name with a neutral one on the same address.
    public static Task ReportSilence(ClientReporter reporter, ConnectionSupervisor.ServerSilence s, int attempt, IEnumerable<StoredSubscription> subscriptions)
    {
        var reference = ServerRefFor(s.Server, subscriptions); var target = ProbeTargetFor(s.Server);
        var facts = new ReportContract.AttemptFacts(CoreCode: s.Check switch { Kvn.Outage.ServerCheck.NoConnection => "TARGET_NETWORK_TIMEOUT", Kvn.Outage.ServerCheck.NoHandshake => "TARGET_TLS_INTERNAL", _ => s.Code.Length > 0 ? s.Code : null }, TrafficFailed: !s.Local && s.Check is not (Kvn.Outage.ServerCheck.NoConnection or Kvn.Outage.ServerCheck.NoHandshake), Attempt: new AttemptBlock(AttemptBlock.Session));
        long down = (long)s.Down.TotalMilliseconds; var keyFp = reference is not null && ReportChecks.V4Live ? KeyFingerprintOf(s.Server) : "";
        return reporter.OnAttempt(reference, s.Server.Scheme, facts, down, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - down, null, target, attempt, s.Server.Name, keyFp: keyFp, running: s.Answered);
    }

    /// The core's code of a failed start. A core that closed before it was ready, or would not take the settings of the server, never spoke to the server: without a code of its own such a start went out as a silent server, the path past the core
    /// was checked and the person read «провайдер блокирует имя сервера» (KVN-4214, 2026-12-26). LOCAL_* stops the path check and says «сервер тут ни при чём». Only the two cores that dial nothing before they are ready: the clients of
    /// Hysteria and NaiveProxy may close because of the server.
    public static string CodeOf(string kind, string message)
    {
        if (kind == "ConfigRefused") return ConfigRefused;   // before the catalog: «invalid UUID» of our own check is not a server that refused the key
        var code = RuntimeErrors.Classify(message).Code; if (code.StartsWith("TARGET_", StringComparison.Ordinal) || code.StartsWith("LOCAL_", StringComparison.Ordinal)) return code;
        return kind == "CoreExited" && (message.StartsWith("Xray:", StringComparison.Ordinal) || message.StartsWith("sing-box", StringComparison.Ordinal)) ? CoreExited : code;
    }
    public const string CoreExited = "LOCAL_CORE_EXITED", ConfigRefused = "LOCAL_CONFIG_REFUSED";

    /// An ended attempt, as the reporter wants it: the core's code from what it said, the carrier and transport from the node.
    public static Task Report(ClientReporter reporter, ConnectAttempt a, IEnumerable<StoredSubscription> subscriptions)
    {
        var reference = ServerRefFor(a.Server, subscriptions); var target = ProbeTargetFor(a.Server);
        string? code = a.Succeeded || a.Cancelled || a.ErrorMessage is null ? null : CodeOf(a.ErrorKind, a.ErrorMessage);
        // the core came up and the check through it got nothing: the request stage (vpnbot 2026-12-04: notice_stage was empty on 6 of 7 failed Windows rows)
        var facts = new ReportContract.AttemptFacts(Cancelled: a.Cancelled, Succeeded: a.Succeeded, CoreCode: code, TrafficFailed: !a.Succeeded && !a.Cancelled && a.ErrorKind == "ProbeFailed", HandshakeSilent: !a.Succeeded && !a.Cancelled && a.ErrorMessage?.Contains(Kvn.Cores.ConnectionSession.AmneziaHandshake, StringComparison.Ordinal) == true, Attempt: new AttemptBlock(a.Trigger, a.LimitMs, a.EntryAnswerMs, a.FirstDataMs));
        // a VLESS start proves nothing about the server by itself: after a success the reporter makes one HTTPS request through the Xray relay (owner decision 19.11.2026)
        var relay = a.Succeeded && a.Relay is not null && ReportContract.ProductsForScheme(a.Server.Scheme).Contains("vless") ? a.Relay : null;
        // reports v4: the key's fingerprint only for a server of the service (vpnbot holds those keys; a person's own key means nothing there), the start's error for the core's error class
        var keyFp = reference is not null && ReportChecks.V4Live ? KeyFingerprintOf(a.Server) : "";
        return reporter.OnAttempt(reference, a.Server.Scheme, facts, a.ElapsedMs, a.StartedAtMs, relay, target, a.Number, a.Server.Name, keyFp: keyFp, startError: a.Succeeded || a.Cancelled ? null : a.ErrorMessage, entry: a.Entry);
    }
}
