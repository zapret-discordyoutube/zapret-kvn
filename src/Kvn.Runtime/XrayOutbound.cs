using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// Ports of `engines/xray_outbound_compat.py` and `engines/tls_fingerprint.py`.
public static class XrayOutbound
{
    static readonly HashSet<string> KcpNetworks = new() { "kcp", "mkcp" }, NoHeaderTypes = new() { "", "none" }, QuicNetworks = new() { "quic", "kcp", "mkcp", "hysteria" };   // hysteria: Xray's Hysteria2 transport is QUIC, a uTLS fingerprint does not apply
    static readonly string[] PrivateDomainSuffixes = { "lan", "localdomain", "example", "invalid", "localhost", "test", "local", "home.arpa", "internal" };
    public const string BrowserTlsFingerprint = "chrome";
    static string Low(JsonNode? n) => (n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToString()).Trim().ToLowerInvariant();

    static JsonObject? KcpSettings(JsonObject outbound)
    {
        if (outbound["streamSettings"] is not JsonObject stream || !KcpNetworks.Contains(Low(stream["network"]))) return null;
        return stream["kcpSettings"] as JsonObject;
    }
    static string KcpHeaderType(JsonObject settings) => settings["header"] is JsonObject h ? Low(h["type"]) : "";

    static bool InNetwork(IPAddress ip, string net, int bits)
    {
        var n = IPAddress.Parse(net).GetAddressBytes(); var a = ip.GetAddressBytes(); if (n.Length != a.Length) return false;
        for (int i = 0; i < bits / 8; i++) if (a[i] != n[i]) return false;
        int rem = bits % 8; return rem == 0 || ((a[bits / 8] ^ n[bits / 8]) >> (8 - rem)) == 0;
    }

    static bool AddressNeedsTransportSecurity(string? address)
    {
        var host = (address ?? "").Trim().Trim('[', ']').ToLowerInvariant().TrimEnd('.'); if (host.Length == 0) return true;
        if (!LooksLikeIp(host, out var ip))
        {
            if (!host.Contains('.')) return false;   // dotless name: private for Xray
            return !PrivateDomainSuffixes.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal));
        }
        if (IPAddress.IsLoopback(ip) || (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && ip.IsIPv6LinkLocal) || (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && InNetwork(ip, "169.254.0.0", 16))) return false;
        return !(InNetwork(ip, "10.0.0.0", 8) || InNetwork(ip, "172.16.0.0", 12) || InNetwork(ip, "192.168.0.0", 16) || InNetwork(ip, "fc00::", 7));
    }

    /// Python `ipaddress.ip_address` acceptance: a dotted IPv4 of four decimal parts, or an IPv6 literal (".NET accepts "1" as 0.0.0.1, Python does not).
    public static bool LooksLikeIp(string host, out IPAddress ip)
    {
        ip = IPAddress.None;
        if (host.Contains(':')) return IPAddress.TryParse(host, out ip!) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        var parts = host.Split('.'); if (parts.Length != 4) return false;
        foreach (var p in parts) if (p.Length == 0 || p.Length > 3 || !p.All(char.IsAsciiDigit) || (p.Length > 1 && p[0] == '0') || int.Parse(p) > 255) return false;
        return IPAddress.TryParse(host, out ip!);
    }

    static string PlainTransportReason(JsonObject outbound)
    {
        var protocol = Low(outbound["protocol"]); if (protocol is not ("vless" or "trojan")) return "";
        var security = outbound["streamSettings"] is JsonObject stream ? Low(stream["security"]) : ""; if (security is not ("" or "none")) return "";
        if (outbound["settings"] is not JsonObject settings) return "";
        var entries = new List<JsonNode?>();
        foreach (var key in new[] { "vnext", "servers" }) if (settings[key] is JsonArray a) entries.AddRange(a);
        entries.Add(settings);   // flat form: address at the top of settings
        var entry = entries.OfType<JsonObject>().FirstOrDefault(i => i["address"] is { } ad && ad.ToString().Length > 0); if (entry is null) return "";
        if (protocol == "vless")
        {
            var enc = new List<JsonNode?> { settings["encryption"], entry["encryption"] };
            if (entry["users"] is JsonArray users) enc.AddRange(users.OfType<JsonObject>().Select(u => u["encryption"]));
            if (enc.Any(v => Low(v) is not ("" or "none"))) return "";
        }
        return AddressNeedsTransportSecurity(entry["address"]?.ToString()) ? $"{protocol.ToUpperInvariant()} без TLS/Reality к публичному адресу запрещён в Xray 26.11 (включите TLS или Reality)" : "";
    }

    /// Empty string: the node builds; otherwise a short reason for the log and the UI.
    public static string Incompatibility(JsonObject outbound)
    {
        var plain = PlainTransportReason(outbound); if (plain.Length > 0) return plain;
        if (Kvn.Domain.XraySettings.UnknownTransport(outbound) is { } transport) return transport is "h2" or "h3" or "http" or "quic" ? $"транспорт «{transport}» удалён в Xray 26.x" : $"Xray не знает транспорта «{(transport.Length > 40 ? transport[..40] + "…" : transport)}»";
        var row = Kvn.Domain.XrayRow.Problem(outbound); if (row.Length > 0) return row;
        var settings = KcpSettings(outbound); if (settings is null) return "";
        if (Low(settings["seed"]).Length > 0) return "mKCP seed удалён в Xray 26.x (нужен finalmask)";
        var header = KcpHeaderType(settings); return NoHeaderTypes.Contains(header) ? "" : $"mKCP header «{header}» удалён в Xray 26.x (нужен finalmask)";
    }

    /// Removes empty kcp `header`/`seed` in place (call on a copy).
    public static JsonObject Normalize(JsonObject outbound)
    {
        var settings = KcpSettings(outbound); if (settings is null) return outbound;
        if (settings.ContainsKey("header") && NoHeaderTypes.Contains(KcpHeaderType(settings))) settings.Remove("header");
        if (settings.ContainsKey("seed") && Low(settings["seed"]).Length == 0) settings.Remove("seed");
        return outbound;
    }

    public static bool TlsOverQuic(JsonObject stream)
    {
        var network = stream["network"] is null ? "tcp" : Low(stream["network"]); if (QuicNetworks.Contains(network)) return true;
        foreach (var key in new[] { "tlsSettings", "realitySettings" })
            if (stream[key] is JsonObject s && s["alpn"] is JsonArray alpn && alpn.Count > 0 && alpn.All(i => Low(i) == "h3")) return true;
        return false;
    }

    /// Where the server of an outbound is and under which name its TLS is opened (null = plain TCP), for one handshake past the core. Null when there is nothing to check over TCP (QUIC, KCP) or the outbound names no server.
    public static (string Host, int Port, string? TlsName)? TcpTarget(JsonObject outbound)
    {
        var stream = outbound["streamSettings"] as JsonObject; if (stream is not null && TlsOverQuic(stream)) return null;
        var settings = outbound["settings"] as JsonObject; var server = (settings?["vnext"] as JsonArray ?? settings?["servers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() ?? settings;
        var host = (server?["address"]?.ToString() ?? "").Trim().Trim('[', ']'); if (host.Length == 0 || !int.TryParse(server!["port"]?.ToString(), out var port) || port <= 0) return null;
        var tls = Low(stream?["security"]) switch { "tls" => stream!["tlsSettings"], "reality" => stream!["realitySettings"], _ => null };
        if (Low(stream?["security"]) is not ("tls" or "reality")) return (host, port, null);
        return (host, port, tls?["serverName"]?.ToString() is { Length: > 0 } name ? name : host);
    }

    /// The browser whose TLS hello Xray sends for this outbound, as the config names it.
    public static string FingerprintOf(JsonObject outbound) => outbound["streamSettings"] is JsonObject s ? (Low(s["security"]) switch { "tls" => s["tlsSettings"], "reality" => s["realitySettings"], _ => null })?["fingerprint"]?.ToString() is { Length: > 0 } f ? f : BrowserTlsFingerprint : BrowserTlsFingerprint;

    /// The copy of a stored outbound that the core gets.
    public static JsonObject ForCore(JsonObject stored) => ApplyBrowserFingerprint(Kvn.Domain.XraySettings.MuxToMultiplex(Kvn.Domain.XraySettings.ToFlat(Kvn.Domain.XraySettings.KnownTransport(Kvn.Domain.XrayRow.WholeNumbers(Kvn.Domain.XrayRow.RepairSpider(Normalize((JsonObject)stored.DeepClone())))))));

    /// Puts `fingerprint: chrome` into an Xray outbound that has none (call on a copy).
    public static JsonObject ApplyBrowserFingerprint(JsonObject outbound)
    {
        if (outbound["streamSettings"] is not JsonObject stream || TlsOverQuic(stream)) return outbound;
        var key = Low(stream["security"]) switch { "tls" => "tlsSettings", "reality" => "realitySettings", _ => null }; if (key is null) return outbound;
        if (stream[key] is not JsonObject settings) { settings = new JsonObject(); stream[key] = settings; }
        if (Low(settings["fingerprint"]).Length == 0) settings["fingerprint"] = BrowserTlsFingerprint;
        return outbound;
    }
}

/// Port of `application/outbound_pool_service.py` for the Xray core.
public sealed class XrayOutboundPool
{
    public const string BalancerTag = "__app_proxy_selector", OutboundPrefix = "__app_proxy_";
    public List<PlanNode> Nodes { get; } = new();
    public Dictionary<string, string> Tags { get; } = new();
    public Dictionary<string, string> Excluded { get; } = new();

    static string StableSuffix(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant()[..20];
    public static string OutboundTag(string nodeId) => OutboundPrefix + StableSuffix(nodeId);
    public bool Contains(string? id) => Tags.ContainsKey(id ?? "");

    public static XrayOutboundPool Build(IEnumerable<PlanNode> nodes)
    {
        var eligible = new List<PlanNode>(); var pool = new XrayOutboundPool();
        foreach (var n in nodes)
        {
            if (n.Core != Kvn.Domain.ProtocolCore.Xray) continue;
            var reason = XrayOutbound.Incompatibility(n.Outbound);
            if (reason.Length > 0) pool.Excluded[n.Id] = reason; else eligible.Add(n);
        }
        eligible.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));   // (sort_order, id); sort_order is 0 for every imported node
        foreach (var n in eligible) { pool.Nodes.Add(n); pool.Tags[n.Id] = OutboundTag(n.Id); }
        return pool;
    }

    public List<JsonObject> Outbounds()
    {
        var result = new List<JsonObject>();
        foreach (var n in Nodes) { var o = XrayOutbound.ForCore(n.Outbound); o["tag"] = Tags[n.Id]; result.Add(o); }
        return result;
    }

    public static void EnsureControlPlane(JsonObject config)
    {
        var routing = config["routing"] as JsonObject ?? (config["routing"] is null ? SingboxContracts.EnsureObject(config, "routing") : throw new ArgumentException("Секция routing Xray должна быть JSON-объектом."));
        var rules = routing["rules"] as JsonArray ?? (routing["rules"] is null ? SingboxContracts.EnsureArray(routing, "rules") : throw new ArgumentException("Секция routing.rules Xray должна быть массивом."));
        foreach (var r in rules) if (r is JsonObject ro && ro["outboundTag"]?.ToString() == "proxy") { ro.Remove("outboundTag"); ro["balancerTag"] = BalancerTag; }
        var balancers = routing["balancers"] as JsonArray ?? (routing["balancers"] is null ? SingboxContracts.EnsureArray(routing, "balancers") : throw new ArgumentException("Секция routing.balancers Xray должна быть массивом."));
        var balancer = new JsonObject { ["tag"] = BalancerTag, ["selector"] = new JsonArray((JsonNode?)OutboundPrefix), ["strategy"] = new JsonObject { ["type"] = "random" } };
        int at = -1; for (int i = 0; i < balancers.Count; i++) if (balancers[i] is JsonObject b && b["tag"]?.ToString() == BalancerTag) { at = i; break; }
        if (at >= 0) balancers[at] = balancer; else balancers.Add(balancer);
        var api = config["api"] as JsonObject ?? (config["api"] is null ? SingboxContracts.EnsureObject(config, "api") : throw new ArgumentException("Секция api Xray должна быть JSON-объектом."));
        var services = api["services"] as JsonArray ?? new JsonArray();
        foreach (var s in new[] { "StatsService", "RoutingService", "HandlerService" }) if (!services.Any(x => x?.ToString() == s)) services.Add(s);
        api["services"] = services;
    }
}

/// Port of `masking/desync.py` (route rules of the packet tricks); the plan rides on a masked outbound copy under `__kvn_desync`.
public static class Desync
{
    public const string CarryKey = "__kvn_desync", SpoofMethod = "wrong-sequence";
    public static JsonObject? Take(JsonObject outbound) { if (outbound[CarryKey] is JsonObject plan) { outbound.Remove(CarryKey); return plan; } outbound.Remove(CarryKey); return null; }

    public static List<string> ServerHosts(JsonObject outbound)
    {
        var hosts = new List<string>(); var settings = outbound["settings"] as JsonObject; if (settings is null) return hosts;
        foreach (var key in new[] { "vnext", "servers" }) if (settings[key] is JsonArray a) foreach (var s in a) if (s is JsonObject so) Add(so);
        Add(settings);   // the flat form
        return hosts;
        void Add(JsonObject at) { var h = (at["address"]?.ToString() ?? "").Trim().Trim('[', ']').ToLowerInvariant(); if (h.Length > 0 && !hosts.Contains(h)) hosts.Add(h); }
    }

    static JsonObject RouteOptions(JsonObject plan)
    {
        var method = plan["method"]?.ToString();
        if (method == "fake") return new JsonObject { ["tls_spoof"] = plan["fake_sni"]?.ToString() ?? "", ["tls_spoof_method"] = SpoofMethod };
        if (method is "disorder" or "split") { var at = plan["split_at"]?.ToString(); return new JsonObject { ["kvn_desync"] = $"{method}:{(string.IsNullOrEmpty(at) ? "sni" : at)}" }; }
        return new JsonObject();
    }

    public static List<JsonObject> RouteRules(IEnumerable<(List<string> Hosts, JsonObject Plan)> targets, string inboundTag, Func<string, IReadOnlyList<string>> knownAddresses)
    {
        var rules = new List<JsonObject>();
        foreach (var (hosts, plan) in targets)
        {
            var options = RouteOptions(plan); if (options.Count == 0 || hosts.Count == 0) continue;
            var domains = new List<string>(); var cidrs = new List<string>();
            foreach (var host in hosts)
            {
                IEnumerable<string> addresses;
                if (XrayOutbound.LooksLikeIp(host, out var ip)) addresses = new[] { ip.ToString() }; else { domains.Add(host); addresses = knownAddresses(host); }
                foreach (var a in addresses) if (XrayOutbound.LooksLikeIp(a, out var pa)) { var cidr = $"{pa}/{(pa.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)}"; if (!cidrs.Contains(cidr)) cidrs.Add(cidr); }
            }
            var rule = new JsonObject { ["inbound"] = new JsonArray((JsonNode?)inboundTag) };
            if (domains.Count > 0) rule["domain"] = new JsonArray(domains.Select(x => (JsonNode?)x).ToArray());
            if (cidrs.Count > 0) rule["ip_cidr"] = new JsonArray(cidrs.Select(x => (JsonNode?)x).ToArray());
            rule["action"] = "route-options"; foreach (var (k, v) in options) rule[k] = v?.DeepClone();
            rules.Add(rule);
        }
        return rules;
    }
}
