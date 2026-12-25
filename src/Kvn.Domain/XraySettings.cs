using System.Text.Json.Nodes;
namespace Kvn.Domain;

/// The two ways to write one server in an Xray outbound: nested (`vnext` / `servers`, one entry with one user) and flat (address, port and the credential right in `settings`).
/// The app keeps every server in the NESTED form: masking, validation, reports and the sing-box translation read it. Xray 26.12.22 removed the nested form, 26.11.9 reads both,
/// so the change of form lives at the two borders only: `ToStored` when a JSON server is imported, `ToFlat` right before the core gets it. Stored servers are never rewritten.
public static class XraySettings
{
    static readonly string[] Endpoint = { "address", "port" };
    static string Protocol(JsonObject outbound) => (outbound["protocol"]?.ToString() ?? "").Trim().ToLowerInvariant();
    /// The list that holds the server, and whether the credential sits in its `users`; null for a protocol that never had a nested form.
    static (string List, bool Users)? Shape(string protocol) => protocol switch
    {
        "vless" or "vmess" => ("vnext", true),
        "trojan" or "shadowsocks" => ("servers", false),
        "socks" or "http" => ("servers", true),
        _ => null,
    };
    static JsonObject? Only(JsonNode? list) => list is JsonArray { Count: 1 } a ? a[0] as JsonObject : null;

    /// The names Xray gave some fields later, and the ones the app reads (Xray still takes both). A server written with the new ones was refused («для REALITY обязателен publicKey») or shown as plain TCP.
    static readonly (string? Section, string New, string Old)[] Renamed = { (null, "method", "network"), (null, "rawSettings", "tcpSettings"), (null, "splithttpSettings", "xhttpSettings"), ("realitySettings", "password", "publicKey") };

    /// In place: an outbound of a subscription in the form and with the names the app keeps.
    public static JsonObject ToStored(JsonObject outbound)
    {
        if (outbound["protocol"] is null) return outbound;
        if (outbound["streamSettings"] is JsonObject stream)
            foreach (var (section, name, old) in Renamed)
                if ((section is null ? stream : stream[section] as JsonObject) is { } at && at[name] is not null) { at.Remove(old); Move(at, at, name, old); }   // with both present Xray takes the new one
        return ToNested(outbound);
    }

    /// In place. An outbound that is already nested, has no address, or is of another protocol is left as it is.
    public static JsonObject ToNested(JsonObject outbound)
    {
        if (Shape(Protocol(outbound)) is not { } shape || outbound["settings"] is not JsonObject settings || settings["address"] is null) return outbound;
        settings.Remove(shape.List);   // Xray itself takes the flat address first and forgets the list
        var entry = new JsonObject(); foreach (var key in Endpoint) Move(settings, entry, key);
        var rest = settings.Select(kv => kv.Key).Where(k => k != "headers").ToList();   // `headers` of an HTTP proxy belong to the outbound in both forms
        if (shape.Users) { var user = new JsonObject(); foreach (var key in rest) Move(settings, user, key); if (user.Count > 0) entry["users"] = new JsonArray(user); }   // an open proxy has no user in either form
        else foreach (var key in rest) Move(settings, entry, key);
        settings[shape.List] = new JsonArray(entry);
        return outbound;
    }

    /// In place. Several servers or several users in one outbound have no flat form: they are left for the core, which refuses them with its own words.
    public static JsonObject ToFlat(JsonObject outbound)
    {
        if (Shape(Protocol(outbound)) is not { } shape || outbound["settings"] is not JsonObject settings) return outbound;
        if (settings["address"] is not null) { settings.Remove(shape.List); return outbound; }
        if (Only(settings[shape.List]) is not { } entry || entry["address"] is null) return outbound;
        JsonObject? user = null;
        if (shape.Users && entry["users"] is JsonArray { Count: > 0 } users) { user = Only(users); if (user is null) return outbound; }
        settings.Remove(shape.List);
        foreach (var key in entry.Select(kv => kv.Key).Where(k => k != "users").ToList()) Move(entry, settings, key);
        if (user is not null) foreach (var key in user.Select(kv => kv.Key).Where(k => !Endpoint.Contains(k)).ToList()) Move(user, settings, key);
        return outbound;
    }

    /// In place, for the core only: two names of a transport that other clients write and Xray does not read. `none` is plain TCP for all of them; Xray stops at «unknown transport protocol: none» and the server could not be used (intake 2026-12-24). Android: `CoreLinkForms`.
    public static JsonObject KnownTransport(JsonObject outbound)
    {
        if (outbound["streamSettings"] is JsonObject stream && stream["network"] is { } network && TransportName(network.ToString()) is var name && name != network.ToString()) stream["network"] = name;
        return outbound;
    }
    /// Public lists glue the name of the server to the transport («tcp#🇫🇮84@channel», the `#` came encoded): one such row made Xray refuse the whole pool, so no server of the list connected (intake 2026-12-25). What stands before the first strange character counts when it is a transport.
    public static string TransportName(string name)
    {
        var low = name.Trim().ToLowerInvariant(); int end = 0; while (end < low.Length && (char.IsAsciiLetterOrDigit(low[end]) || low[end] == '-')) end++;
        if (end > 0 && end < low.Length && (Transports.Contains(low[..end]) || low[..end] == "none")) name = low = low[..end];
        return low switch { "" or "none" => "tcp", "websocket" => "ws", _ => name };
    }
    /// What Xray 26.12.22 can build (`infra/conf/transport_internet.go`, TransportProtocol.Build).
    public static readonly IReadOnlySet<string> Transports = new HashSet<string> { "raw", "tcp", "xhttp", "splithttp", "kcp", "mkcp", "grpc", "ws", "websocket", "httpupgrade", "hysteria", "masque", "xdrive" };
    /// The transport of an outbound the core would refuse by its name; null = the core knows it.
    public static string? UnknownTransport(JsonObject outbound)
    {
        if (outbound["streamSettings"] is not JsonObject stream) return null;
        foreach (var key in new[] { "method", "network" }) if (stream[key] is { } value && TransportName(value.ToString()).Trim().ToLowerInvariant() is var name && !Transports.Contains(name)) return name;
        return null;
    }

    /// Xray's other names of the same Shadowsocks ciphers; sing-box, which owns Shadowsocks here, knows only the `-ietf-` spelling and skips the server («unknown method: chacha20-poly1305»).
    public static string ShadowsocksMethod(string method) => method.Trim().ToLowerInvariant() switch
    {
        "aead_aes_128_gcm" => "aes-128-gcm",
        "aead_aes_256_gcm" => "aes-256-gcm",
        "chacha20-poly1305" or "aead_chacha20_poly1305" => "chacha20-ietf-poly1305",
        "xchacha20-poly1305" or "aead_xchacha20_poly1305" => "xchacha20-ietf-poly1305",
        "plain" => "none",
        var known => known,
    };

    /// The floor Xray 26.11.9 gave every `concurrency` from 0 up; 26.12.22 takes the number as it is, so the floor moved here and a saved setting opens as many connections as before.
    public const int MinInnerConns = 128;

    /// In place, for the core only: the stored `mux` object (Xray up to 26.11.9) becomes `settings.multiplex` of 26.12.22, which ignores the old one with a warning. Below zero meant «not multiplexed» and is left out here.
    /// Two things have no counterpart: Trojan has no multiplex at all, and TCP inside mux with UDP outside (`xudpConcurrency` -1) puts UDP into the same connection, as 0 does.
    public static JsonObject MuxToMultiplex(JsonObject outbound)
    {
        if (outbound["mux"] is not JsonObject mux) return outbound;
        outbound.Remove("mux");
        if (Protocol(outbound) is not ("vless" or "vmess") || outbound["settings"] is not JsonObject settings || settings["multiplex"] is not null || !string.Equals(mux["enabled"]?.ToString(), "true", StringComparison.OrdinalIgnoreCase)) return outbound;
        var result = new JsonObject(); int tcp = Number("concurrency"), udp = Number("xudpConcurrency");
        if (tcp >= 0) result["maxInnerConns"] = Math.Max(tcp, MinInnerConns);
        if (udp > 0) result["xudpMaxInnerConns"] = udp;
        if (result.Count == 0) return outbound;
        if (mux["xudpProxyUDP443"]?.ToString() is { Length: > 0 } quic) result["xudpProxyUDP443"] = quic;
        settings["multiplex"] = result; return outbound;
        int Number(string key) => int.TryParse(mux[key]?.ToString(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    static void Move(JsonObject from, JsonObject to, string key, string? name = null) { if (!from.TryGetPropertyValue(key, out var value)) return; from.Remove(key); to[name ?? key] = value; }
}
