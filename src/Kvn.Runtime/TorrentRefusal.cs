using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// A torrent never goes through the servers (owner 2026-12-25 23:34: torrents stay past the VPN as the template has it, one that got into it anyway is refused at once by its handshake, without a message, with one line in the journal). The template sends the torrent programs
/// and a recognised handshake directly, so this acts only where the person's own rules, or a changed order, would send one to a server: before every such rule stands its copy with «and it is a BitTorrent handshake over TCP» that refuses, and the same before the end of the list when the rest
/// goes to a server. A torrent the rules send directly is not touched. UDP is not judged: the core's test of uTP is one version digit and a length, a game or a call can look like it. Honest limit, measured 2026-12-26: a torrent client hides its handshake by default, so what works is the
/// list of the programs; this is the net under it. The bytes are read by the sniff of the template, nothing waits longer than before. The journal line is the core's (patch torrent-refused). The same rules as Android `TorrentRefusal`.
public static class TorrentRefusal
{
    static readonly HashSet<string> Names = new() { "domain", "domain_suffix", "domain_keyword", "domain_regex" }, Addresses = new() { "ip_cidr", "ip_is_private", "rule_set", "geoip" }, NotServers = new() { "direct", "block", "dns", "tailscale" };
    static readonly HashSet<string> Action = new() { "action", "outbound", "override_address", "override_port", "override_gateway", "network_strategy", "fallback_delay", "udp_disable_domain_unmapping", "udp_connect", "udp_timeout", "tls_fragment", "tls_fragment_fallback_delay", "tls_record_fragment", "tls_spoof", "tls_spoof_method" };
    const int FirstPort = 1024;

    static JsonObject Handshake() => new() { ["network"] = "tcp", ["protocol"] = "bittorrent" };
    /// A logical rule: the conditions of the rule stay whole, whatever they are.
    static JsonObject Refuse(JsonObject? where) { var both = new JsonArray(); if (where is not null) both.Add(where); both.Add(Handshake()); return new() { ["type"] = "logical", ["mode"] = "and", ["rules"] = both, ["action"] = "reject" }; }
    public static bool IsOwn(JsonNode? rule) => rule is JsonObject o && o["action"]?.ToString() == "reject" && o["rules"] is JsonArray { Count: > 0 } all && JsonNode.DeepEquals(all[^1], Handshake());

    /// The peers of a torrent are addresses on high ports: a rule about names only, or about ports like 443, cannot meet one.
    static bool MayBeTorrent(JsonObject rule)
    {
        if (rule.Any(p => Names.Contains(p.Key)) && !rule.Any(p => Addresses.Contains(p.Key))) return false;
        if (rule.ContainsKey("port_range") || rule["port"] is not { } port) return true;
        var ports = port is JsonArray many ? many.Select(p => p?.ToString()) : new[] { port.ToString() }; return ports.Any(p => !int.TryParse(p, out var n) || n >= FirstPort);
    }

    /// Changes the copy it is given (the config the core is started with), never the stored template or the plan.
    public static JsonObject Apply(JsonObject config)
    {
        if (config["route"] is not JsonObject route || config["outbounds"] is not JsonArray outbounds) return config;
        var servers = outbounds.OfType<JsonObject>().Concat((config["endpoints"] as JsonArray)?.OfType<JsonObject>() ?? Array.Empty<JsonObject>()).Where(o => o["type"]?.ToString() is { } type && !NotServers.Contains(type)).Select(o => o["tag"]?.ToString()).OfType<string>().ToHashSet();
        var rules = new JsonArray();
        foreach (var node in (route["rules"] as JsonArray ?? new()).Where(r => !IsOwn(r)))
        {
            if (node is JsonObject rule && (rule["action"]?.ToString() ?? "route") == "route" && rule["outbound"]?.ToString() is { } to && servers.Contains(to) && MayBeTorrent(rule))
                rules.Add(Refuse(new JsonObject(rule.Where(p => !Action.Contains(p.Key)).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())))));
            rules.Add(node?.DeepClone());
        }
        if ((route["final"]?.ToString() ?? outbounds.OfType<JsonObject>().FirstOrDefault()?["tag"]?.ToString()) is { } last && servers.Contains(last)) rules.Add(Refuse(null));
        route["rules"] = rules; return config;
    }
}
