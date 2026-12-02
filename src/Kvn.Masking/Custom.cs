using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Masking;

/// «Свои значения»: the whole global set as JSON in the format shared with Android (port of the parsing half of `ui/masking_dialog.py`). A set with an error is never saved: the core must not get what it would refuse.
public static class Custom
{
    public static List<string> Problems(MaskSet m)
    {
        var problems = new List<Problem>();
        if (m.WireGuard is not null) problems.AddRange(WireGuardRules.Validate(m.WireGuard));
        if (m.Xray is not null) problems.AddRange(XrayRules.Validate(m.Xray));
        if (m.Singbox is not null) problems.AddRange(SingboxRules.Validate(m.Singbox));
        return Problem.Errors(problems).Select(p => p.Message).ToList();
    }

    public static (MaskSet? Masking, List<string> Problems) Parse(string text)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException e) { return (null, new() { $"Это не JSON: {e.Message.Split(" Path:")[0].TrimEnd('.')} (строка {(e.LineNumber ?? 0) + 1})." }); }
        if (root is not JsonObject obj) return (null, new() { "Нужен JSON-объект с разделами wireguard, xray, singbox." });
        var unknown = obj.Select(kv => kv.Key).Where(k => k is not ("wireguard" or "xray" or "singbox")).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) return (null, new() { $"Неизвестные разделы: {string.Join(", ", unknown)}." });
        var masking = Codec.DecodeMasking(obj); var problems = Problems(masking);
        return problems.Count > 0 ? (null, problems) : (masking, new());
    }

    /// The text the dialog opens with.
    public static string Text(MaskSet m) => Codec.EncodeMasking(m).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
