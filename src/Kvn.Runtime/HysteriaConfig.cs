using System.Text.Json.Nodes;
using Kvn.Import;
namespace Kvn.Runtime;

/// Port of `engines/hysteria/config_adapter.py` (`build_uri_client_config`): an ephemeral config for the OFFICIAL Hysteria client built from the
/// original URI; Node.link stays untouched.
public static class HysteriaConfig
{
    static readonly HashSet<string> TrueValues = new() { "1", "true", "yes", "on", "t" }, FalseValues = new() { "0", "false", "no", "off", "f" };

    static bool? ParseBool(string? v) { var n = (v ?? "").Trim().ToLowerInvariant(); return TrueValues.Contains(n) ? true : FalseValues.Contains(n) ? false : null; }

    static string QueryValue(IReadOnlyList<(string Key, string Value)> items, string canonical, params string[] aliases)
    {
        string? empty = null;
        foreach (var (k, v) in items) if (k == canonical) { if (v.Length > 0) return v; empty = v; }
        var folded = canonical.ToLowerInvariant();
        foreach (var (k, v) in items) if (k.ToLowerInvariant() == folded) { if (v.Length > 0) return v; empty ??= v; }
        foreach (var alias in aliases)
        {
            foreach (var (k, v) in items) if (k == alias) { if (v.Length > 0) return v; empty ??= v; }
            var af = alias.ToLowerInvariant();
            foreach (var (k, v) in items) if (k.ToLowerInvariant() == af) { if (v.Length > 0) return v; empty ??= v; }
        }
        return empty ?? "";
    }

    static string AppendOfficialQueryAliases(string rawUri, IReadOnlyList<(string Key, string Value)> items)
    {
        var additions = new List<(string, string)>();
        foreach (var (canonical, aliases) in new (string, string[])[] { ("sni", new[] { "peer" }), ("insecure", new[] { "skip-cert-verify", "skip_cert_verify", "allow_insecure", "allowInsecure" }), ("obfs", Array.Empty<string>()), ("obfs-password", new[] { "obfs_password" }), ("pinSHA256", new[] { "pin_sha256", "pinsha256" }), ("ech", Array.Empty<string>()) })
        {
            if (items.Any(i => i.Key == canonical)) continue;
            var value = QueryValue(items, canonical, aliases); if (value.Length == 0) continue;
            if (canonical == "insecure") { var b = ParseBool(value); if (b is not null) value = b.Value ? "true" : "false"; }
            additions.Add((canonical, value));
        }
        if (additions.Count == 0) return rawUri;
        var parsed = UrlSplit.Parse(rawUri); var suffix = string.Join("&", additions.Select(a => $"{a.Item1}={Uri.EscapeDataString(a.Item2)}"));
        return parsed.With(query: parsed.Query.Length > 0 ? $"{parsed.Query}&{suffix}" : suffix).Geturl();
    }

    static string RuntimeServerUri(string rawUri, JsonObject outbound, IReadOnlyList<(string Key, string Value)> items)
    {
        if (QueryValue(items, "mport", "ports").Length == 0) return rawUri;
        List<string> ports;
        if (outbound["server_ports"] is JsonArray sp && sp.Count > 0) ports = sp.Select(x => (x?.ToString() ?? "").Replace(":", "-")).ToList();
        else { int port = outbound["server_port"] is { } n && int.TryParse(n.ToString(), out var pv) ? pv : 0; if (port <= 0) return rawUri; ports = new() { port.ToString() }; }
        var parsed = UrlSplit.Parse(rawUri); var host = parsed.Hostname ?? ""; if (host.Length == 0) return rawUri;
        if (host.Contains(':') && !host.StartsWith('[')) host = $"[{host}]";
        var userinfo = parsed.Netloc.Contains('@') ? parsed.Netloc[..parsed.Netloc.LastIndexOf('@')] + "@" : "";
        return parsed.With(netloc: $"{userinfo}{host}:{string.Join(",", ports)}").Geturl();
    }

    /// How long the connection to the server may hear nothing before it counts as dead (owner 2026-12-31: a live connection is never cut by us). The 30 s of the official client broke every open connection when the network was gone for 40 s (a lift, a tunnel of the metro); with 120 s,
    /// the most the core takes, they go on, also from another outside port. QUIC takes the smaller number of the two sides, so a server that says 30 s keeps its 30. Measured on the official client and server 2.14.1. Written into the config of a running line, like `XrayPatience`.
    public const string MaxIdle = "120s";

    public static JsonNode Patient(JsonNode config)
    {
        if (config is not JsonObject o) return config;
        if (o["quic"] is not JsonObject quic) { if (o["quic"] is not null) return config; quic = new JsonObject(); o["quic"] = quic; }
        quic["maxIdleTimeout"] ??= MaxIdle; return config;
    }

    public static JsonObject BuildUriClientConfig(string rawUri, JsonObject outbound, string relayHost, int relayPort, string relayUser, string relayPassword)
    {
        var pairs = UrlSplit.ParseQueryPairs(UrlSplit.Parse(rawUri).Query);
        var serverUri = RuntimeServerUri(AppendOfficialQueryAliases(rawUri, pairs), outbound, pairs);
        var config = new JsonObject
        {
            ["server"] = serverUri, ["lazy"] = true, ["quic"] = new JsonObject { ["disableChromeParrot"] = true },
            ["socks5"] = new JsonObject { ["listen"] = $"{relayHost}:{relayPort}", ["username"] = relayUser, ["password"] = relayPassword, ["disableUDP"] = false },
        };
        var tlsSource = outbound["tls"] as JsonObject ?? new JsonObject(); var tls = new JsonObject();
        var sni = QueryValue(pairs, "sni", "peer"); if (sni.Length == 0) sni = tlsSource["server_name"]?.ToString() ?? ""; if (sni.Length > 0) tls["sni"] = sni;
        var insecure = ParseBool(QueryValue(pairs, "insecure", "skip-cert-verify", "skip_cert_verify", "allow_insecure", "allowInsecure"));
        if (insecure is not null) tls["insecure"] = insecure.Value; else if (tlsSource["insecure"] is JsonValue iv && iv.TryGetValue<bool>(out var ib) && ib) tls["insecure"] = true;
        var pin = QueryValue(pairs, "pinSHA256", "pin_sha256", "pinsha256"); if (pin.Length > 0) tls["pinSHA256"] = pin;
        var ech = QueryValue(pairs, "ech"); if (ech.Length > 0) tls["ech"] = ech;
        if (tls.Count > 0) config["tls"] = tls;
        var obfsType = QueryValue(pairs, "obfs").Trim().ToLowerInvariant();
        if (obfsType.Length > 0)
        {
            var obfs = new JsonObject { ["type"] = obfsType };
            if (obfsType is "salamander" or "gecko") obfs[obfsType] = new JsonObject { ["password"] = QueryValue(pairs, "obfs-password", "obfs_password") };
            config["obfs"] = obfs;
        }
        var hop = QueryValue(pairs, "hopInterval", "hop_interval");
        if (hop.Length > 0) config["transport"] = new JsonObject { ["type"] = "udp", ["udp"] = new JsonObject { ["hopInterval"] = hop } };
        var bw = new JsonObject();
        foreach (var (src, dst) in new[] { ("up_mbps", "up"), ("down_mbps", "down") })
            if (outbound[src] is JsonValue v && !v.TryGetValue<bool>(out _) && decimal.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) bw[dst] = $"{Math.Max(0, (int)Math.Truncate(d))} mbps";
        if (bw.Count > 0) config["bandwidth"] = bw;
        return config;
    }

    /// The server's name or address and its FIRST port (a port-hopping list keeps only its first port); null when the config has no usable server (port of `server_endpoint`).
    public static (string Host, int Port)? ServerEndpoint(JsonObject config)
    {
        var raw = config["server"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var parts = Kvn.Import.UrlSplit.Parse(raw); var host = parts.Hostname ?? ""; if (host.Length == 0) return null;
        var netloc = parts.Netloc; var hostport = netloc[(netloc.LastIndexOf('@') + 1)..];
        string ports;
        if (hostport.StartsWith('[')) { int close = hostport.IndexOf(']'); ports = close < 0 ? "" : hostport[(close + 1)..]; }
        else { int colon = hostport.IndexOf(':'); ports = colon < 0 ? "" : hostport[colon..]; }   // partition(":") keeps the colon and what follows
        string first = ports.Length > 0 ? ports.TrimStart(':').Replace('-', ',').Split(',')[0].Trim() : "";
        if (first.Length == 0) return (host, 443);
        return first.All(c => char.IsAsciiDigit(c)) && int.TryParse(first, out var port) ? (host, port) : null;
    }

    /// A copy of the config whose server is a local UDP relay; the server's name stays in the TLS SNI (port of `relay_server_config`). Used when the connection enters through the WARP hop in the proxy mode: nothing captures the
    /// client's own UDP socket there, so it talks to a loopback `direct` inbound of sing-box, which carries the datagrams to the real server through the hop. Certificate checks and pinning are unchanged (the SNI is the real name).
    public static JsonObject RelayServerConfig(JsonObject config, string relayHost, int relayPort)
    {
        var raw = config["server"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : ""; var parts = Kvn.Import.UrlSplit.Parse(raw); var host = parts.Hostname ?? "";
        var relayed = (JsonObject)config.DeepClone(); if (host.Length == 0) return relayed;
        var tls = relayed["tls"] as JsonObject ?? new JsonObject(); relayed["tls"] = tls; if (!tls.ContainsKey("sni")) tls["sni"] = host;
        var netloc = parts.Netloc; int at = netloc.LastIndexOf('@'); var userinfo = at < 0 ? "" : netloc[..(at + 1)];
        relayed["server"] = (parts.Scheme.Length > 0 ? parts.Scheme + "://" : "") + userinfo + relayHost + ":" + relayPort + parts.Path + (parts.Query.Length > 0 ? "?" + parts.Query : "") + (parts.Fragment.Length > 0 ? "#" + parts.Fragment : "");
        return relayed;
    }
}

