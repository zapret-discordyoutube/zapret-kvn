using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// Python's `json.dumps(node, separators=(",", ":"), ensure_ascii=...)` for the trees the reports are made of. .NET's encoder cannot be told to leave a character outside the BMP unescaped, and it writes `\uD83C` in capitals where Python writes `\ud83c`;
/// a report body is compared byte for byte with what Python sends, so the writer is here.
public static class PyJson
{
    public static string Dumps(JsonNode? node, bool ensureAscii)
    {
        var sb = new StringBuilder(); Write(sb, node, ensureAscii); return sb.ToString();
    }

    static void Write(StringBuilder sb, JsonNode? node, bool ascii)
    {
        switch (node)
        {
            case null: sb.Append("null"); break;
            case JsonObject o: { sb.Append('{'); bool first = true; foreach (var kv in o) { if (!first) sb.Append(','); first = false; Str(sb, kv.Key, ascii); sb.Append(':'); Write(sb, kv.Value, ascii); } sb.Append('}'); break; }
            case JsonArray a: { sb.Append('['); for (int i = 0; i < a.Count; i++) { if (i > 0) sb.Append(','); Write(sb, a[i], ascii); } sb.Append(']'); break; }
            case JsonValue v:
                if (v.TryGetValue<string>(out var s)) Str(sb, s, ascii);
                else if (v.TryGetValue<bool>(out var b)) sb.Append(b ? "true" : "false");
                else if (v.TryGetValue<long>(out var l)) sb.Append(l.ToString(CultureInfo.InvariantCulture));
                else if (v.TryGetValue<int>(out var i32)) sb.Append(i32.ToString(CultureInfo.InvariantCulture));
                else sb.Append(v.ToJsonString());
                break;
        }
    }

    static void Str(StringBuilder sb, string text, bool ascii)
    {
        sb.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break; case '\\': sb.Append("\\\\"); break; case '\n': sb.Append("\\n"); break; case '\r': sb.Append("\\r"); break; case '\t': sb.Append("\\t"); break; case '\b': sb.Append("\\b"); break; case '\f': sb.Append("\\f"); break;
                default: if (c < 0x20 || (ascii && c > 0x7e))   /* ensure_ascii escapes everything outside space..~ (DEL too); without it only the controls */ sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c); break;
            }
        }
        sb.Append('"');
    }
}
