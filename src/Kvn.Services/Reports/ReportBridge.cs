using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Cores;
namespace Kvn.Services.Reports;

/// What a connect attempt looked like when it ended (the facts the reporter turns into a report).
public sealed record ConnectAttempt(StoredServer Server, TunnelMode Mode, bool Succeeded, bool Cancelled, string? ErrorMessage, long ElapsedMs, long StartedAtMs, int Number, Relay? Relay, int HttpPort);

/// Whether this build may report to the service at all. The reports go to a production service (vpnbot's ingest); a Dev build of the new app must not put its attempts into the figures of the shipped apps until the owner decides it (plan item «Client reports»,
/// owner decision pending). So the answer is a constant, not a setting: flipping it is a code change that follows that decision. (The Python app's own guard is the same idea: only the shipped exe reports, and a developer's run from source never does.)
public static class ReportsPolicy
{
    public const bool SendsFromDevBuilds = false;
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
        if (node.SubscriptionId.Length == 0) return null; var sub = subscriptions.FirstOrDefault(s => s.Id == node.SubscriptionId); if (sub is null || !sub.Service) return null;
        if (!sub.ServerIds.TryGetValue(node.ProviderName, out var entry)) return null; var products = ReportContract.ProductsForScheme(node.Scheme);
        return products.Contains(entry.Product) ? entry : null;
    }

    /// The server of a node as a path-check target: address, port, TLS name, whether TLS, whether UDP.
    public static ProbeTarget? ProbeTargetFor(StoredServer node)
    {
        var host = (node.Server ?? "").Trim(); int port = node.Port; if (host.Length == 0 || port is <= 0 or >= 65536) return null;
        var scheme = (node.Scheme ?? "").ToLowerInvariant(); bool udp = new[] { "hysteria2", "hy2", "wireguard", "awg", "amneziawg", "wg", "tuic" }.Contains(scheme);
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

    /// An ended attempt, as the reporter wants it: the core's code from what it said, the carrier and transport from the node.
    public static Task Report(ClientReporter reporter, ConnectAttempt a, IEnumerable<StoredSubscription> subscriptions)
    {
        var reference = ServerRefFor(a.Server, subscriptions); var target = ProbeTargetFor(a.Server);
        string? code = a.Succeeded || a.Cancelled || a.ErrorMessage is null ? null : RuntimeErrors.Classify(a.ErrorMessage).Code;
        var facts = new ReportContract.AttemptFacts(Cancelled: a.Cancelled, Succeeded: a.Succeeded, CoreCode: code);
        // a VLESS start proves nothing about the server by itself: after a success the reporter makes one HTTPS request through the Xray relay (owner decision 19.11.2026)
        var relay = a.Succeeded && a.Relay is not null && ReportContract.ProductsForScheme(a.Server.Scheme).Contains("vless") ? a.Relay : null;
        return reporter.OnAttempt(reference, a.Server.Scheme, facts, a.ElapsedMs, a.StartedAtMs, relay, target, a.Number, a.Server.Name);
    }
}
