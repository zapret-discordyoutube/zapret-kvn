using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Import;

/// Port of `validate_node_outbound`: what makes a parsed server impossible to run, said before it reaches the list. Returns null for a runnable one.
public static class NodeValidation
{
    static readonly string[] RangeKeys = { "h1", "h2", "h3", "h4", "content_padding_addition", "rekey_after_time", "rekey_timeout", "reject_after_time", "keepalive_timeout", "max_handshake_attempts" };
    static readonly string[] RemovedKeys = { "j1", "j2", "j3", "itime" }, StrKeys = { "i1", "i2", "i3", "i4", "i5" };
    static readonly Regex BytesTag = new(@"<b\s+0x([0-9A-Fa-f]*)>", RegexOptions.Compiled);
    static string Low(JsonNode? n) => LinkParser.StrOr(n).Trim().ToLowerInvariant();
    static bool Has(JsonObject o, string key) => LinkParser.Truthy(o[key]);

    public static string? Problem(ImportedNode node)
    {
        var outbound = node.Outbound; var nativeType = Low(outbound["type"]); var protocol = Low(outbound["protocol"]);
        var label = node.Name.Length > 0 ? node.Name : nativeType;
        if (nativeType.Length > 0 && protocol.Length == 0)
        {
            if (nativeType == "wireguard") return WireGuard(outbound, node.Name.Length > 0 ? node.Name : nativeType);
            if (nativeType is "hysteria" or "hysteria2" or "tuic")
            {
                var server = LinkParser.StrOr(outbound["server"]).Trim(); bool hasPort = Has(outbound, "server_port") || Has(outbound, "server_ports");
                if (server.Length == 0 || !hasPort) return $"Сервер {label} не содержит адрес или порт для {nativeType}.";
            }
            if (nativeType == "hysteria")
            {
                if (!(Has(outbound, "auth") || LinkParser.StrOr(outbound["auth_str"]).Length > 0)) return $"Сервер {label} не содержит auth для Hysteria.";
                if (!(Has(outbound, "up") || Has(outbound, "up_mbps"))) return $"Сервер {label} не содержит upload bandwidth для Hysteria.";
                if (!(Has(outbound, "down") || Has(outbound, "down_mbps"))) return $"Сервер {label} не содержит download bandwidth для Hysteria.";
            }
            else if (nativeType == "hysteria2" && LinkParser.StrOr(outbound["password"]).Length == 0) return $"Сервер {label} не содержит password для Hysteria2.";
            else if (nativeType == "tuic" && LinkParser.StrOr(outbound["uuid"]).Length == 0) return $"Сервер {label} не содержит UUID для TUIC.";
            return null;
        }
        if (protocol == "vmess" && outbound["settings"] is JsonObject vs && vs["vnext"] is JsonArray vnext)
            foreach (var entry in vnext.OfType<JsonObject>()) if (entry["users"] is JsonArray users)
                foreach (var user in users.OfType<JsonObject>())
                {
                    int alter; try { alter = LinkParser.IntOr(user["alterId"], 0, "alterId"); } catch (LinkParseException) { alter = 0; }
                    if (alter > 0) return $"Сервер {(node.Name.Length > 0 ? node.Name : node.Server)} использует VMess с alterId > 0 (старый протокол без AEAD). Ядро Xray его не поддерживает: нужен сервер с alterId=0.";
                }
        if (outbound["streamSettings"] is not JsonObject stream) return null;
        // VLESS, VMess and Trojan are always run by Xray, which accepts no allowInsecure without a pin.
        if (protocol is "vless" or "vmess" or "trojan" && TlsProblem(node, stream) is { } tls) return tls;
        if (Low(stream["security"]) != "reality") return null;
        var reality = stream["realitySettings"] as JsonObject ?? new JsonObject();
        if (LinkParser.StrOr(reality["publicKey"]).Trim().Length > 0) return null;
        var name = (node.Name.Length > 0 ? node.Name : node.Server.Length > 0 ? node.Server : "безымянный сервер").Trim();
        return $"Сервер {name} не может быть запущен: для REALITY обязателен publicKey (параметр pbk в VLESS-ссылке), но в этой ссылке он пустой или отсутствует.";
    }

    /// `xray_core_tls_problem`: Xray 26.x removed `allowInsecure`; the core refuses to start with it unless a certificate pin is set.
    static string? TlsProblem(ImportedNode node, JsonObject stream)
    {
        if (stream["tlsSettings"] is not JsonObject tls) return null;
        bool insecure = tls["allowInsecure"] switch { JsonValue v when v.TryGetValue<string>(out var s) => s.ToLowerInvariant() is "1" or "true" or "yes" or "on", var n => LinkParser.Truthy(n) };
        if (!insecure || LinkParser.StrOr(tls["pinnedPeerCertSha256"]).Trim().Length > 0) return null;
        var name = (node.Name.Length > 0 ? node.Name : node.Server.Length > 0 ? node.Server : "безымянный сервер").Trim();
        return $"Сервер {name} не может быть запущен ядром Xray: ссылка требует allowInsecure=1 (отключить проверку сертификата), а Xray 26.x убрал эту возможность. Попросите у провайдера ссылку с отпечатком сертификата (параметр pcs=<sha256>) либо уберите allowInsecure=1, если сертификат у сервера обычный.";
    }

    static string? WireGuard(JsonObject o, string label)
    {
        if (LinkParser.StrOr(o["private_key"]).Trim().Length == 0) return $"Сервер {label} не содержит private_key для WireGuard.";
        if (o["peers"] is not JsonArray peers || peers.Count == 0) return $"Сервер {label} не содержит peers для WireGuard.";
        foreach (var p in peers)
        {
            if (p is not JsonObject peer || LinkParser.StrOr(peer["public_key"]).Trim().Length == 0) return $"Сервер {label}: у peer отсутствует public_key.";
            if (LinkParser.StrOr(peer["address"]).Trim().Length == 0 || !Has(peer, "port")) return $"Сервер {label}: у peer отсутствует address или port.";
        }
        if (o["amnezia"] is not JsonObject am) return null;
        foreach (var key in new[] { "jc", "jmin", "jmax" })
            if (am[key] is { } v && !(v is JsonValue jv && (LinkParser.TryNumber(jv, out _) || jv.TryGetValue<bool>(out _)))) return $"Сервер {label}: параметр amnezia `{key}` должен быть числом.";
        if (am["header_protection_key"] is { } hpk)
        {
            try { LinkParser.WgKey(LinkParser.PyStr(hpk), "HeaderProtectionKey"); } catch (LinkParseException e) { return $"Сервер {label}: {e.Message}"; }
        }
        foreach (var key in RangeKeys)
        {
            if (am[key] is not { } value) continue;
            bool typeOk = value is JsonObject || (value is JsonValue jv && !jv.TryGetValue<bool>(out _) && (LinkParser.TryNumber(jv, out _) || jv.TryGetValue<string>(out _)));
            if (!typeOk) return $"Сервер {label}: параметр amnezia `{key}` должен быть числом или диапазоном \"A-B\".";
            try { LinkParser.WgUint32RangeNode(value, key); } catch (LinkParseException e) { return $"Сервер {label}: {e.Message}"; }
        }
        foreach (var key in RemovedKeys)
            if (am[key] is { } v && !(v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length == 0)) return $"Сервер {label}: параметр amnezia `{key}` не поддерживается ядром sing-box extended 2.6.x.";
        // An odd number of hex digits in `<b 0x...>` tags passes `sing-box check` but kills the runtime (IPC error -22).
        foreach (var key in StrKeys)
            if (am[key] is JsonValue sv && sv.TryGetValue<string>(out var text))
                foreach (Match m in BytesTag.Matches(text)) if (m.Groups[1].Length % 2 != 0) return $"AWG: нечётное число hex-символов в {key.ToUpperInvariant()}.";
        return null;
    }
}
