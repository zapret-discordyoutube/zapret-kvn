using System.Net;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
namespace Kvn.Zapret;

/// Where the selected VPN server lives on the wire: its kind (tcp, quic, wireguard; each has its own strategy), transport, hosts and ports. Zapret applies its per-server rule by
/// exact IP + transport + port. Port of `engines/zapret/endpoint.py`.
public sealed record ServerEndpoint(string Kind, IReadOnlyList<string> Hosts, IReadOnlyList<string> Ports)
{
    public Transport Transport => Kind == "tcp" ? Transport.Tcp : Transport.Udp;
    public string PortFilter => string.Join(",", Ports);
    public bool Equals(ServerEndpoint? o) => o is not null && Kind == o.Kind && Hosts.SequenceEqual(o.Hosts) && Ports.SequenceEqual(o.Ports);
    public override int GetHashCode() => HashCode.Combine(Kind, string.Join("|", Hosts), string.Join("|", Ports));
}

public sealed record ResolvedEndpoint(ServerEndpoint Endpoint, IReadOnlyList<string> Ips);

public static class Endpoints
{
    public static readonly IReadOnlyDictionary<string, string> KindTitles = new Dictionary<string, string> { ["tcp"] = "TCP-серверы", ["quic"] = "QUIC-серверы", ["wireguard"] = "WireGuard" };
    public static readonly IReadOnlyDictionary<string, string> KindProtocols = new Dictionary<string, string> { ["tcp"] = "VLESS, VMess, Trojan, Shadowsocks, SOCKS, HTTP", ["quic"] = "Hysteria, Hysteria2, TUIC, VLESS по QUIC/KCP", ["wireguard"] = "WireGuard и AmneziaWG" };
    static readonly HashSet<string> Tcp = new() { "vless", "vmess", "trojan", "shadowsocks", "ss", "socks", "socks5", "http", "https" }, Quic = new() { "hysteria", "hysteria2", "hy2", "tuic" }, Wireguard = new() { "wireguard", "awg" }, UdpStreams = new() { "quic", "kcp", "mkcp" };

    static string PortToken(JsonNode? value)
    {
        var text = (value is null ? "" : value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToString()).Trim().Replace(':', '-'); if (text.Length == 0) return "";
        var parts = text.Split('-', 2); if (!int.TryParse(parts[0], out var start) || !int.TryParse(parts.Length > 1 && parts[1].Length > 0 ? parts[1] : parts[0], out var end)) return "";
        if (!(1 <= start && start <= end && end <= 65535)) return ""; return start == end ? start.ToString() : $"{start}-{end}";
    }
    static IReadOnlyList<string> Ports(IEnumerable<JsonNode?> values, JsonNode? fallback)
    {
        var tokens = values.Select(PortToken).Where(t => t.Length > 0).Distinct().ToList();
        if (tokens.Count == 0) { var t = PortToken(fallback); if (t.Length > 0) tokens.Add(t); }
        return tokens.OrderBy(t => int.Parse(t.Split('-')[0])).ToList();
    }
    static string Host(JsonNode? v) => (v is null ? "" : v is JsonValue j && j.TryGetValue<string>(out var s) ? s : v.ToString()).Trim().Trim('[', ']').TrimEnd('.');
    static string Low(JsonNode? v) => (v is null ? "" : v is JsonValue j && j.TryGetValue<string>(out var s) ? s : v.ToString()).Trim().ToLowerInvariant();

    /// The remote endpoint a node really connects to, or null if it cannot be targeted.
    public static ServerEndpoint? ForNode(PlanNode? node)
    {
        if (node is null) return null; var outbound = node.Outbound; var scheme = (node.Scheme ?? "").Trim().ToLowerInvariant();
        var protocol = Low(outbound["protocol"]); if (protocol.Length == 0) protocol = Low(outbound["type"]); if (protocol.Length == 0) protocol = scheme;
        int nodePort = node.Port; bool IsOneOf(HashSet<string> set) => set.Contains(protocol) || set.Contains(scheme);
        if (IsOneOf(Wireguard))
        {
            var hosts = new List<string>(); var portValues = new List<JsonNode?>();
            foreach (var p in outbound["peers"] as JsonArray ?? new JsonArray()) if (p is JsonObject peer) { if (Host(peer["address"]).Length > 0) hosts.Add(Host(peer["address"])); portValues.Add(peer["port"]); }
            if (hosts.Count == 0 && Host(node.Server).Length > 0) hosts.Add(Host(node.Server));
            var ports = Ports(portValues, JsonValue.Create(nodePort)); if (hosts.Count == 0 || ports.Count == 0) return null;
            return new ServerEndpoint("wireguard", hosts.Distinct().ToList(), ports);
        }
        if (IsOneOf(Quic))
        {
            var host = Host(outbound["server"]); if (host.Length == 0) host = Host(node.Server);
            var hopping = outbound["server_ports"]; var values = new List<JsonNode?>(); if (hopping is JsonArray ha) values.AddRange(ha); else if (hopping is not null && !(hopping is JsonValue hv && hv.TryGetValue<string>(out var hs) && hs.Length == 0)) values.Add(hopping);
            values.Add(outbound["server_port"]); var ports = Ports(values, JsonValue.Create(nodePort)); if (host.Length == 0 || ports.Count == 0) return null;
            return new ServerEndpoint("quic", new[] { host }, ports);
        }
        if (!IsOneOf(Tcp)) return null;
        string network = outbound["streamSettings"] is JsonObject stream ? (Low(stream["network"]).Length > 0 ? Low(stream["network"]) : "tcp") : outbound["transport"] is JsonObject tr ? (Low(tr["type"]).Length > 0 ? Low(tr["type"]) : "tcp") : "tcp";
        var h = Host(node.Server); JsonNode? port = JsonValue.Create(nodePort);
        if (h.Length == 0 || nodePort == 0) { h = Host(outbound["server"]); port = outbound["server_port"] ?? JsonValue.Create(0); }   // native sing-box JSON nodes keep the endpoint in the outbound itself
        var p2 = Ports(Array.Empty<JsonNode?>(), port); if (h.Length == 0 || p2.Count == 0) return null;
        // VLESS/VMess over QUIC or mKCP travel as UDP: a UDP rule is what matches.
        return new ServerEndpoint(UdpStreams.Contains(network) ? "quic" : "tcp", new[] { h }, p2);
    }

    /// The server's IPs by the trusted path (DoH by IP, the system resolver, the remembered address); a literal IP as is.
    public static async Task<HashSet<string>> ResolveHostAsync(string host, BootstrapDns dns, CancellationToken ct = default)
    {
        host = Host(JsonValue.Create(host)); if (host.Length == 0) return new();
        if (IPAddress.TryParse(host, out var literal)) return new() { literal.ToString() };
        try { return new((await dns.ResolveAsync(host, ct: ct)).Addresses); }
        catch (System.Net.Sockets.SocketException e) { throw new IOException(e.Message, e); }   // the system resolver's refusal: the callers know «no address» as an IOException, a bare SocketException went past them as a crash report (1.0.4)
    }

    public static async Task<ResolvedEndpoint> ResolveAsync(ServerEndpoint endpoint, BootstrapDns dns, CancellationToken ct = default)
    {
        var ips = new HashSet<string>(); foreach (var h in endpoint.Hosts) ips.UnionWith(await ResolveHostAsync(h, dns, ct));
        if (ips.Count == 0) throw new IOException($"не удалось определить IP: {string.Join(", ", endpoint.Hosts)}");
        return new ResolvedEndpoint(endpoint, ips.OrderBy(i => IPAddress.Parse(i).AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 4 : 6).ThenBy(i => i, StringComparer.Ordinal).ToList());
    }
}
