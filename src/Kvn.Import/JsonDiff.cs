using System.Text.Json.Nodes;
namespace Kvn.Import;

/// Structural JSON comparison that reports PATHS and KINDS of differences, never values (test output must not leak secrets).
public static class JsonDiff
{
    public static List<string> Paths(JsonNode? expected, JsonNode? actual, string path = "$")
    {
        var d = new List<string>(); Walk(expected, actual, path, d); return d;
    }

    static void Walk(JsonNode? e, JsonNode? a, string path, List<string> d)
    {
        if (e is null && a is null) return;
        if (e is null) { d.Add($"{path} (extra in c#)"); return; }
        if (a is null) { d.Add($"{path} (missing in c#)"); return; }
        if (e is JsonObject eo)
        {
            if (a is not JsonObject ao) { d.Add($"{path} (type)"); return; }
            foreach (var (k, v) in eo) { if (!ao.ContainsKey(k)) d.Add($"{path}.{k} (missing in c#)"); else Walk(v, ao[k], $"{path}.{k}", d); }
            foreach (var (k, _) in ao) if (!eo.ContainsKey(k)) d.Add($"{path}.{k} (extra in c#)");
            return;
        }
        if (e is JsonArray ea)
        {
            if (a is not JsonArray aa) { d.Add($"{path} (type)"); return; }
            if (ea.Count != aa.Count) { d.Add($"{path} (length {ea.Count} vs {aa.Count})"); return; }
            for (int i = 0; i < ea.Count; i++) Walk(ea[i], aa[i], $"{path}[{i}]", d);
            return;
        }
        var ev = e.AsValue(); var av = a.AsValue();
        if (ev.TryGetValue<string>(out var es)) { if (!av.TryGetValue<string>(out var asx) || !string.Equals(es, asx, StringComparison.Ordinal)) d.Add($"{path} (value)"); return; }
        if (ev.TryGetValue<bool>(out var eb)) { if (!av.TryGetValue<bool>(out var ab) || eb != ab) d.Add($"{path} (value)"); return; }
        // numbers: compare by value whatever the CLR type behind the node is (int, long, double or a parsed JSON number)
        if (decimal.TryParse(ev.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var en))
        { if (!decimal.TryParse(av.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var an) || en != an) d.Add($"{path} (value)"); return; }
        d.Add($"{path} (unknown kind)");
    }
}
