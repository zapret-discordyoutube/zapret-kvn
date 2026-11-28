using System.Text.Json.Nodes;
namespace Kvn.Masking;

/// Python-shaped reading of loosely typed JSON: `x or default`, `str(x)`, `isinstance(x, int)` (a bool is not an int, `3.0` is not an int).
internal static class J
{
    public static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v => decimal.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d != 0 : true,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => true,
    };
    public static string Str(JsonNode? n) => n switch { null => "None", JsonValue v when v.TryGetValue<string>(out var s) => s, JsonValue v when v.TryGetValue<bool>(out var b) => b ? "True" : "False", _ => n.ToJsonString() };
    public static string StrOr(JsonNode? n, string fallback) => Truthy(n) ? Str(n) : fallback;
    public static bool IsInt(JsonNode? n, out long value)
    {
        value = 0;
        if (n is not JsonValue v || v.TryGetValue<string>(out _) || v.TryGetValue<bool>(out _)) return false;
        var raw = v.ToJsonString();
        if (raw.Length == 0 || !raw.All(c => char.IsAsciiDigit(c) || c == '-') || !System.Numerics.BigInteger.TryParse(raw, out var big)) return false;
        value = big > long.MaxValue ? long.MaxValue : big < long.MinValue ? long.MinValue : (long)big;   // an absurd number stays absurd (the range checks refuse it) instead of reading as absent
        return true;
    }
    public static bool IsTrue(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static bool? Bool(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    public static long? Int(JsonObject o, string key) => IsInt(o[key], out var i) ? i : null;
    public static string? String(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static Span? SpanOf(JsonObject o, string key)
    {
        var n = o[key];
        if (n is JsonValue v && v.TryGetValue<string>(out var s)) return Span.Parse(s);
        if (IsInt(n, out var i) && i >= 0) return i <= int.MaxValue ? Span.Of((int)i) : null;
        return null;
    }
    public static JsonObject? Obj(JsonObject o, string key) => o[key] as JsonObject;
}
