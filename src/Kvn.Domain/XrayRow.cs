using System.Text.Json.Nodes;
namespace Kvn.Domain;

/// What Xray 26 is known to refuse in one server before it dials anything. The core stops at the first server it cannot build, and the pool holds the whole library, so one such row of a public list costs every start a second and a half
/// and, after three of them, the switch without a restart. The rules are the ones met in real lists and in people's journals (2026-12-26); whatever is not here is still found by the core itself (`XrayControl.AfterRefusal`).
/// Checked against the core in `PublicListTests`.
public static class XrayRow
{
    static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "";
    static readonly HashSet<string> RealityTransports = new() { "raw", "tcp", "xhttp", "splithttp", "grpc" };

    /// Empty = nothing known against it.
    public static string Problem(JsonObject outbound)
    {
        var protocol = Text(outbound["protocol"]).Trim().ToLowerInvariant();
        if (outbound["streamSettings"] is JsonObject stream && Text(stream["security"]).Trim().ToLowerInvariant() == "reality")
        {
            if (!RealityTransports.Contains(XraySettings.TransportName(Text(stream["method"] ?? stream["network"])).Trim().ToLowerInvariant())) return "REALITY работает только с транспортами RAW, XHTTP и gRPC";
            var reality = stream["realitySettings"] as JsonObject; var key = Text(reality?["password"]) is { Length: > 0 } p ? p : Text(reality?["publicKey"]); if (!IsRealityKey(key)) return "ключ REALITY записан с ошибкой";
            if (!IsShortId(Text(reality?["shortId"]))) return "shortId REALITY записан с ошибкой";
        }
        if (protocol is not ("vless" or "vmess") || User(outbound) is not { } user) return "";
        if (!IsUserId(Text(user["id"]))) return "UUID записан с ошибкой";
        return protocol == "vless" && Text(user["flow"]) is not ("" or "xtls-rprx-vision" or "xtls-rprx-vision-udp443") ? "режим flow этого сервера Xray не поддерживает" : "";
    }

    static JsonObject? User(JsonObject outbound)
    {
        if (outbound["settings"] is not JsonObject settings) return null; if (settings["id"] is not null) return settings;   // the flat form
        return (settings["vnext"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["users"] is JsonArray users ? users.OfType<JsonObject>().FirstOrDefault() : null;
    }

    /// 32 bytes in base64url without padding.
    public static bool IsRealityKey(string key) => key.Length == 43 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    public static bool IsShortId(string id) => id.Length <= 16 && id.Length % 2 == 0 && id.All(char.IsAsciiHexDigit);

    /// `uuid.ParseString` of the core: 1 to 30 bytes are a name (a UUID is made of it), 32 to 36 are the UUID itself, with or without the dashes.
    public static bool IsUserId(string id)
    {
        int bytes = System.Text.Encoding.UTF8.GetByteCount(id); if (bytes is < 32 or > 36) return bytes is > 0 and <= 30;
        int at = 0; foreach (var group in new[] { 8, 4, 4, 4, 12 }) { if (at < id.Length && id[at] == '-') at++; if (at + group > id.Length) return false; for (int i = 0; i < group; i++) if (!char.IsAsciiHexDigit(id[at + i])) return false; at += group; }
        return true;
    }

    /// In place, for the core only: some panels write whole numbers of the XHTTP settings as «5.0», Go refuses that for an integer and the core ends («cannot unmarshal number 5.0», two public lists of 2026-12-26).
    public static JsonObject WholeNumbers(JsonObject outbound)
    {
        if (outbound["streamSettings"] is JsonObject stream) foreach (var key in new[] { "xhttpSettings", "splithttpSettings" }) Walk(stream[key]); return outbound;
        static void Walk(JsonNode? node)
        {
            if (node is JsonObject o) foreach (var (k, v) in o.ToList()) { if (Whole(v) is { } n) o[k] = n; else Walk(v); }
            else if (node is JsonArray a) for (int i = 0; i < a.Count; i++) { if (Whole(a[i]) is { } n) a[i] = n; else Walk(a[i]); }
        }
        static long? Whole(JsonNode? v) => v is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number && value.ToJsonString() is var text && text.Contains('.') && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d) && Math.Abs(d) < 1e15 ? (long)d : null;
    }

    /// In place, for the core only: `spiderX` that does not start with «/» stops the core. It is the page a REALITY client opens on the front's site by itself after a failed proof, no server depends on it: an encoded one is decoded, rubbish is dropped («/»).
    public static JsonObject RepairSpider(JsonObject outbound)
    {
        if ((outbound["streamSettings"] as JsonObject)?["realitySettings"] is not JsonObject reality || Text(reality["spiderX"]) is not { Length: > 0 } spider || spider[0] == '/') return outbound;
        for (int i = 0; i < 3 && spider.StartsWith('%'); i++) { var next = Uri.UnescapeDataString(spider); if (next == spider) break; spider = next; }
        if (spider.Length > 0 && spider[0] == '/') reality["spiderX"] = spider; else reality.Remove("spiderX"); return outbound;
    }
}
