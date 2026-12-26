using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Import;

public sealed class SubscriptionParseException(string message) : Exception(message);

/// Port of `importer/subscription_parser.py` for a raw HTTP body: decode, then parse every line, the single WireGuard config, or a JSON document of outbounds.
public static partial class SubscriptionPayload
{
    static readonly string[] KnownSchemes = { "vless://", "vmess://", "trojan://", "ss://", "hysteria://", "hysteria2://", "hy2://", "tuic://", "naive+https://", "naive+quic://", "socks://", "socks5://", "http://", "https://" };
    static readonly Regex Base64Alphabet = new(@"^[A-Za-z0-9_+/=-]+$", RegexOptions.Compiled);
    public const int MaxNodes = 10_000;

    public static string DecodeUtf8(byte[] payload)
    {
        int skip = payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF ? 3 : 0;
        try { return new UTF8Encoding(false, true).GetString(payload, skip, payload.Length - skip); }
        catch (DecoderFallbackException) { throw new SubscriptionParseException("Ответ подписки не является UTF-8 текстом"); }
    }

    public static bool LooksLikePlain(string text)
    {
        var stripped = text.TrimStart('\uFEFF', '\r', '\n', ' ', '\t'); var lowered = stripped.ToLowerInvariant();
        return KnownSchemes.Any(s => lowered.StartsWith(s, StringComparison.Ordinal)) || lowered.StartsWith('{') || lowered.StartsWith('[') || lowered.Contains("[interface]")
            || KnownSchemes.Any(s => lowered.Contains("\n" + s, StringComparison.Ordinal));
    }

    public static string? DecodeWholeBodyBase64(string text)
    {
        var stripped = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (stripped.Length == 0 || LooksLikePlain(text) || !Base64Alphabet.IsMatch(stripped)) return null;
        var padded = stripped + new string('=', (4 - stripped.Length % 4) % 4);
        try
        {
            var bytes = Convert.FromBase64String(padded.Replace('-', '+').Replace('_', '/'));
            var decoded = DecodeUtf8(bytes);
            return LooksLikePlain(decoded) ? decoded : null;
        }
        catch (Exception e) when (e is FormatException or SubscriptionParseException) { return null; }
    }

    const string UnroutableServer = "0.0.0.0";

    /// The text of a body the way the parser reads it (UTF-8, BOM dropped, a whole-body base64 decoded): the `# key: value` header lines live there.
    public static string BodyText(byte[] body)
    {
        var text = DecodeUtf8(body).TrimStart('\uFEFF'); var decoded = DecodeWholeBodyBase64(text); return decoded != null ? decoded.TrimStart('\uFEFF') : text;
    }

    /// Identity of a server's outbound without display fields (tag, name, remarks, pinned hash): equal when the provider changed only labels.
    public static string SourceKeyOf(System.Text.Json.Nodes.JsonObject outbound) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes((WithoutDisplayFields(outbound) ?? new System.Text.Json.Nodes.JsonObject()).ToJsonString()))).ToLowerInvariant();
    /// Hash of what the outbound JSON omits (the original Hysteria2 / Naive line), so two keys of one server do not collapse into one.
    public static string FingerprintOf(string link) => Fingerprint(new ImportedNode("", "", "", 0, link, new System.Text.Json.Nodes.JsonObject()));
    /// The outbound as sorted compact JSON: equal text = equal outbound.
    public static string CanonicalOutbound(System.Text.Json.Nodes.JsonObject outbound) => Sorted(outbound)!.ToJsonString();
    static System.Text.Json.Nodes.JsonNode? Sorted(System.Text.Json.Nodes.JsonNode? n) => n switch
    {
        System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(o.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value)))),
        System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray(a.Select(Sorted).ToArray()),
        _ => n?.DeepClone(),
    };

    /// `parse_subscription_payload` (without the include/exclude filters and hidden keys, which the app has no screen for yet).
    public static (List<ImportedNode> nodes, List<string> warnings, int skipped) Parse(byte[] body)
    {
        var text = DecodeUtf8(body).TrimStart('\uFEFF');
        var decoded = DecodeWholeBodyBase64(text); if (decoded != null) text = decoded.TrimStart('\uFEFF');
        var (nodes, warnings, skipped) = ParseNodes(text);
        if (nodes.Count == 0) throw new SubscriptionParseException("Подписка не содержит валидных серверов: " + (warnings.Count > 0 ? warnings[0] : "поддерживаемые серверы не найдены"));
        if (ProviderNotice(nodes) is { } notice) throw new SubscriptionParseException(notice);
        // The same outbound under the same name twice is one server.
        var seen = new HashSet<string>(); var kept = new List<ImportedNode>();
        foreach (var node in nodes)
        {
            var providerName = node.Name.Length > 0 ? node.Name : node.Server.Length > 0 ? node.Server : node.Scheme;
            var key = string.Join("\0", SourceKey(node), Fingerprint(node), providerName);
            if (!seen.Add(key)) { skipped++; continue; }
            kept.Add(node);
            if (kept.Count > MaxNodes) throw new SubscriptionParseException($"Подписка содержит больше {MaxNodes} серверов");
        }
        return (kept, warnings, skipped);
    }

    /// Our own key service puts such rows at 127.0.0.1:1 or at a name in `.invalid` (a replaced link, no keys yet). Port 1 only: a program of the person's own on this computer is a real server.
    static bool DeadRow(ImportedNode n) => n.Server.Trim() is var host && (host == UnroutableServer || host == "127.0.0.1" && n.Port == 1 || host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase));

    /// A placeholder answer instead of a list: panels report a revoked subscription or a device limit with HTTP 200 and servers at 0.0.0.0, the text in their names.
    static string? ProviderNotice(List<ImportedNode> nodes)
    {
        if (!nodes.All(DeadRow)) return null;
        var text = string.Join(" ", nodes.Select(n => string.Join(" ", n.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(l => l.Length > 0)); if (text.Length > 300) text = text[..300]; text = text.Trim();
        return text.Length == 0 ? "Провайдер вернул только серверы-заглушки 0.0.0.0 вместо подписки" : $"Провайдер сообщает: {text}";
    }

    static readonly HashSet<string> DisplayFields = new() { "tag", "remarks", "name", "certificate_sha256" };
    static JsonNode? WithoutDisplayFields(JsonNode? n) => n switch
    {
        JsonObject o => new JsonObject(o.Where(kv => !DisplayFields.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, WithoutDisplayFields(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(WithoutDisplayFields).ToArray()),
        _ => n?.DeepClone(),
    };
    static string SourceKey(ImportedNode n) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes((WithoutDisplayFields(n.Outbound) ?? new JsonObject()).ToJsonString()))).ToLowerInvariant();
    /// A secret-safe hash of what the outbound JSON omits (the original Hysteria2 / Naive line), so two keys of one server do not collapse into one.
    static string Fingerprint(ImportedNode n)
    {
        var link = (n.Link ?? "").Trim(); var colon = link.IndexOf(':');
        if (colon > 0 && link[..colon].ToLowerInvariant() is "hy2" or "hysteria2") { var rest = link[(colon + 1)..]; int h = rest.IndexOf('#'); return Hash("hysteria2:" + (h >= 0 ? rest[..h] : rest)); }
        try { var k = NaiveKey.Parse(link); return Hash($"naive:{k.ClientId}@{k.Host}:{k.Port}"); } catch (NaiveKeyException) { return ""; }
    }
    static string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    static (List<ImportedNode> nodes, List<string> warnings, int skipped) ParseNodes(string text)
    {
        var stripped = text.Trim();
        if (LinkParser.LooksLikeWireGuardConf(stripped))
        {
            try { var node = LinkParser.ParseSingle(stripped); var problem = NodeValidation.Problem(node); if (problem != null) throw new SubscriptionParseException(problem); return (new() { node }, new(), 0); }
            catch (Exception e) when (e is not OperationCanceledException) { return (new(), new() { e.Message }, 1); }
        }
        if (stripped.StartsWith('{') || stripped.StartsWith('['))
        {
            JsonNode? payload = null; try { payload = JsonNode.Parse(stripped); } catch (JsonException) { }
            if (payload is not null) return ParseJsonNodes(payload);
        }
        var nodes = new List<ImportedNode>(); var warnings = new List<string>(); int skipped = 0, index = 0;
        foreach (var rawLine in LinkParser.SplitLines(text))
        {
            index++; var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal)) continue;
            ImportedNode node;
            try { node = LinkParser.ParseSingle(line); var problem = NodeValidation.Problem(node); if (problem != null) throw new SubscriptionParseException(problem); }
            catch (Exception e) when (e is not OperationCanceledException) { skipped++; warnings.Add($"Строка {index}: {e.Message}"); continue; }
            nodes.Add(node);
            if (nodes.Count > MaxNodes) throw new SubscriptionParseException($"Подписка содержит больше {MaxNodes} серверов");
        }
        return (nodes, warnings, skipped);
    }
}
