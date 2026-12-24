using System.Text.Json.Nodes;
using Kvn.Domain;
namespace Kvn.Runtime;

/// Port of `engines/singbox/config_builder.build_singbox_outbound`: the protocols sing-box itself owns (Shadowsocks, SOCKS, HTTP and the
/// user's own native sing-box outbounds such as TUIC, Hysteria v1, anytls). VLESS, VMess and Trojan belong to Xray, Hysteria2 to the official
/// Hysteria client, WireGuard/AWG to Amnezia, NaiveProxy keys to the stock naive client: none of them is ever translated here.
public static class SingboxOutbound
{
    static readonly HashSet<string> Supported = new() { "shadowsocks", "socks", "http" };
    static string Low(JsonNode? n) => (n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString()).Trim().ToLowerInvariant();
    static string Str(JsonNode? n) => n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToString();
    static int Int(JsonNode? n) { if (n is JsonValue v) { if (v.TryGetValue<string>(out var s)) return int.TryParse(s, out var r) ? r : 0; if (decimal.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) return (int)d; } return 0; }

    /// True when the node is a sing-box endpoint (WireGuard/AWG), not an outbound.
    public static bool IsEndpoint(JsonObject outbound) => Low(outbound["type"]) == "wireguard" && Str(outbound["protocol"]).Length == 0;

    public static JsonObject Build(PlanNode node, string tag = "proxy")
    {
        var source = (JsonObject)node.Outbound.DeepClone(); var protocol = Low(source["protocol"]); var nativeType = Low(source["type"]);
        if (node.Core != ProtocolCore.SingBox) throw new ArgumentException("VLESS, VMess and Trojan belong to Xray; Hysteria2 belongs to the official Hysteria core.");
        if (nativeType.Length > 0 && protocol.Length == 0)
        {
            // App-private keys (`_dns`, ...) are not in the sing-box schema and its strict decoder rejects them.
            var clean = new JsonObject(); foreach (var (k, v) in source) if (!k.StartsWith('_')) clean[k] = v?.DeepClone();
            if (nativeType == "shadowsocks" && clean["method"] is { } method) clean["method"] = Kvn.Domain.XraySettings.ShadowsocksMethod(method.ToString());
            clean["tag"] = tag; return clean;
        }
        if (!Supported.Contains(protocol)) throw new ArgumentException($"Текущий сервер нельзя конвертировать в native sing-box outbound: protocol `{(protocol.Length > 0 ? protocol : "unknown")}`");
        var sb = new JsonObject { ["type"] = protocol }; var settings = source["settings"] as JsonObject ?? new JsonObject(); var stream = source["streamSettings"] as JsonObject ?? new JsonObject();
        var first = settings["servers"] is JsonArray a && a.Count > 0 && a[0] is JsonObject o ? o : new JsonObject();
        if (protocol == "shadowsocks") { sb["server"] = Str(first["address"]); sb["server_port"] = Int(first["port"]); sb["method"] = Kvn.Domain.XraySettings.ShadowsocksMethod(Str(first["method"]) ?? ""); sb["password"] = Str(first["password"]); }
        else
        {
            sb["server"] = Str(first["address"]); sb["server_port"] = Int(first["port"]);
            if (first["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u) { sb["username"] = Str(u["user"]); sb["password"] = Str(u["pass"]); }
        }
        ApplyTls(sb, stream, protocol); sb["tag"] = tag; return sb;
    }

    /// The sing-box outbounds of these protocols have no `tls` field (the real pinned core refuses the config: `decode config: outbounds[0].tls: json: unknown field "tls"`; the schema agrees, only `http` has it among the three). The Python planner wrote the field anyway,
    /// so a SOCKS node of an Xray JSON import with `security: tls` could never connect and the user saw a core failure. The honest answer is to say so before the cores start (Xray's own `socks` outbound can carry TLS, but that is a change of core ownership, not an approximation inside sing-box).
    static readonly HashSet<string> NoTlsField = new() { "socks", "shadowsocks" };
    public static string NoTlsMessage(string protocol) => $"{protocol.ToUpperInvariant()} поверх TLS ядро sing-box не поддерживает: в его outbound «{protocol}» нет настройки tls. Этот сервер подключить нельзя, пока нет ядра для такого сочетания.";

    static void ApplyTls(JsonObject sb, JsonObject stream, string protocol)
    {
        var security = Low(stream["security"]); if (security is not ("tls" or "reality")) return;
        if (NoTlsField.Contains(protocol)) throw new ArgumentException(NoTlsMessage(protocol));
        var tls = new JsonObject { ["enabled"] = true };
        // No `fp` in the link: a Chrome handshake, not the Go library's ClientHello (QUIC does not use uTLS).
        var defaultFp = XrayOutbound.TlsOverQuic(stream) ? "" : XrayOutbound.BrowserTlsFingerprint;
        if (security == "reality")
        {
            var r = stream["realitySettings"] as JsonObject ?? new JsonObject(); tls["server_name"] = Str(r["serverName"]);
            var fp = Str(r["fingerprint"]); if (fp.Length == 0) fp = defaultFp; if (fp.Length > 0) tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = fp };
            tls["reality"] = new JsonObject { ["enabled"] = true, ["public_key"] = Str(r["publicKey"]), ["short_id"] = Str(r["shortId"]) };
        }
        else
        {
            var t = stream["tlsSettings"] as JsonObject ?? new JsonObject(); var sn = Str(t["serverName"]); if (sn.Length > 0) tls["server_name"] = sn;
            if (t["alpn"] is JsonArray alpn && alpn.Count > 0) tls["alpn"] = alpn.DeepClone();
            var fp = Str(t["fingerprint"]); if (fp.Length == 0) fp = defaultFp; if (fp.Length > 0) tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = fp };
            // sing-box cannot pin the SHA-256 of the whole certificate, so the pin is not enforced here (only the Xray core checks it).
            bool insecure = t["allowInsecure"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
            if (insecure || Str(t["pinnedPeerCertSha256"]).Trim().Length > 0) tls["insecure"] = true;
        }
        sb["tls"] = tls;
    }
}
