using System.Text;
using System.Text.RegularExpressions;
namespace Kvn.Import;

public sealed class SubscriptionParseException(string message) : Exception(message);

/// Port of the decoding half of `importer/subscription_parser.py` (slice 1: URI lists and WireGuard configs; JSON subscriptions follow).
public static class SubscriptionPayload
{
    static readonly string[] KnownSchemes = { "vless://", "vmess://", "trojan://", "ss://", "hysteria://", "hysteria2://", "hy2://", "tuic://", "naive+https://", "socks://", "socks5://", "http://", "https://" };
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

    /// `parse_subscription_payload` for a raw HTTP body: decode, then parse every line or the single WireGuard config.
    public static (List<ImportedNode> nodes, List<string> warnings, int skipped) Parse(byte[] body)
    {
        var text = DecodeUtf8(body).TrimStart('\uFEFF');
        var decoded = DecodeWholeBodyBase64(text); if (decoded != null) text = decoded.TrimStart('\uFEFF');
        var stripped = text.Trim();
        if (LinkParser.LooksLikeWireGuardConf(stripped))
        {
            try { return (new() { LinkParser.ParseSingle(stripped) }, new(), 0); }
            catch (LinkParseException e) { return (new(), new() { e.Message }, 1); }
        }
        if (stripped.StartsWith('{') || stripped.StartsWith('[')) throw new NotPortedException("JSON subscription body");
        var nodes = new List<ImportedNode>(); var warnings = new List<string>(); int skipped = 0, index = 0;
        foreach (var rawLine in LinkParser.SplitLines(text))
        {
            index++; var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal)) continue;
            try { nodes.Add(LinkParser.ParseSingle(line)); }
            catch (LinkParseException e) { skipped++; warnings.Add($"Строка {index}: {e.Message}"); continue; }
            if (nodes.Count > MaxNodes) throw new SubscriptionParseException($"Подписка содержит больше {MaxNodes} серверов");
        }
        if (nodes.Count == 0) throw new SubscriptionParseException("Подписка не содержит валидных серверов: " + (warnings.Count > 0 ? warnings[0] : "поддерживаемые серверы не найдены"));
        return (nodes, warnings, skipped);
    }
}
