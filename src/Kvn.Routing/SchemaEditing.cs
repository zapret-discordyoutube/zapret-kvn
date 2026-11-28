using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

/// Which editor a field of the structured routing pages gets (the `create_editor` of `ui/singbox/fields.py`).
public enum EditorKind { Bool, Enum, Tag, Text, List, ChoiceList, Json, NestedList, Object, Union }

/// How typed text becomes a JSON value and how it is written into the object (port of the pure parts of `ui/singbox/fields.py` and `singbox_config/document.py:store_list`): the editors of the page only show and collect text,
/// everything that decides what lands in the user's JSON is here and is proven against the real editors of the Python app, run headless.
public static partial class SchemaEditing
{
    [GeneratedRegex(@"^[-+]?(((\d+(\.\d*)?|\.\d+)(ns|us|µs|μs|ms|s|m|h|d))+|0)$")] private static partial Regex DurationRe();
    [GeneratedRegex(@"^-?\d+$")] private static partial Regex SignedDigits();
    public const string DurationHint = "длительность вида 300ms, 5s, 1m, 1h, 1d";

    // ---- classification ----
    /// `create_editor`: the kind of editor, and the shape it is built for (an array of scalars is edited as a listable scalar).
    public static (EditorKind Kind, Shape Shape) KindFor(Shape shape, string name, bool canOpenList)
    {
        var kind = shape.Kind;
        if (shape.Listable)
        {
            if (kind == "enum" || (kind == "string" && shape.TagRef is not null)) return (EditorKind.ChoiceList, shape);
            if (kind is "string" or "int" or "duration" or "union") return (EditorKind.List, shape);
            return (EditorKind.Json, shape);
        }
        switch (kind)
        {
            case "bool": return (EditorKind.Bool, shape);
            case "enum": return (EditorKind.Enum, shape);
            case "string" when shape.TagRef is not null: return (EditorKind.Tag, shape);
            case "string" or "int" or "duration": return (EditorKind.Text, shape);
            case "union":
                if (shape.Alts.Any(a => a.Kind == "object")) return (EditorKind.Union, shape);
                if (shape.Alts.All(a => a.Scalar)) return (EditorKind.Text, shape);
                return (EditorKind.Json, shape);
            case "array":
            {
                var item = shape.Item;
                if (item is { Kind: "string", TagRef: not null }) return (EditorKind.ChoiceList, new Shape("string", Listable: true, Item: item));
                if (item is { Scalar: true }) return (EditorKind.List, new Shape(item.Kind, Listable: true, Item: item));
                if (item is { Kind: "object" } && name == "rules" && canOpenList) return (EditorKind.NestedList, shape);
                return (EditorKind.Json, shape);
            }
            case "object" when shape.Node is not null && shape.Node.Count > 0: return (EditorKind.Object, shape);
            default: return (EditorKind.Json, shape);
        }
    }

    // ---- text -> value ----
    static bool IsPyDigit(char c) => char.IsDigit(c);   // Unicode decimal digits, like Python's int()

    /// Python `int(text)` for a stripped string: an optional sign, decimal digits (any script) with single underscores between them.
    public static bool TryPyInt(string text, out long value)
    {
        value = 0; if (text.Length == 0) return false; int i = 0; bool negative = false;
        if (text[0] is '+' or '-') { negative = text[0] == '-'; i = 1; }
        if (i >= text.Length) return false; long acc = 0; bool lastUnderscore = true;   // true at the start: a leading underscore is refused
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '_') { if (lastUnderscore) return false; lastUnderscore = true; continue; }
            if (!IsPyDigit(c)) return false;
            lastUnderscore = false; int digit = (int)char.GetNumericValue(c); try { acc = checked(acc * 10 + digit); } catch (OverflowException) { return false; }
        }
        if (lastUnderscore) return false; value = negative ? -acc : acc; return true;
    }

    /// `_convert_scalar`: the JSON value the shape expects, or an error text (ValueError of the original): the duration one carries its hint.
    public static (JsonNode? Value, string? Error) ConvertScalar(string text, Shape shape)
    {
        text = PyStrip(text);
        JsonNode? Int() => TryPyInt(text, out var v) ? JsonValue.Create(v) : null;
        if (shape.Kind == "int") return Int() is { } n ? (n, null) : (null, "int");
        if (shape.Kind == "union")
        {
            var kinds = shape.Alts.Select(a => a.Kind).ToHashSet();
            if (kinds.Contains("int") && SignedDigits().IsMatch(text) && TryPyInt(text, out var iv)) return (JsonValue.Create(iv), null);
            if (kinds.Contains("bool") && text is "true" or "false") return (JsonValue.Create(text == "true"), null);
            return (JsonValue.Create(text), null);
        }
        if (shape.Kind == "enum" && shape.EnumValues.Count > 0 && shape.EnumValues.All(IsInteger)) return Int() is { } m ? (m, null) : (null, "int");
        if (shape.Kind == "duration" && !DurationRe().IsMatch(text)) return (null, DurationHint);
        return (JsonValue.Create(text), null);
    }

    static bool IsInteger(JsonNode? n) => n is JsonValue v && (v.TryGetValue<int>(out _) || v.TryGetValue<long>(out _)) && !v.TryGetValue<bool>(out _);

    /// Python `str.strip()`: Unicode white space on both ends.
    public static string PyStrip(string s) => s.Trim();

    // ---- equality like Python's `==` on parsed JSON (True == 1, 1 == 1.0) ----
    public static bool PyEquals(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        switch (a, b)
        {
            case (JsonObject x, JsonObject y): return x.Count == y.Count && x.All(kv => y.TryGetPropertyValue(kv.Key, out var other) && PyEquals(kv.Value, other));
            case (JsonArray x, JsonArray y): return x.Count == y.Count && x.Zip(y).All(p => PyEquals(p.First, p.Second));
            case (JsonValue x, JsonValue y):
                if (x.TryGetValue<string>(out var sx)) return y.TryGetValue<string>(out var sy) && sx == sy;
                if (y.TryGetValue<string>(out _)) return false;
                return Num(x) is { } nx && Num(y) is { } ny && nx == ny;
            default: return false;
        }
    }
    static double? Num(JsonValue v) => v.TryGetValue<bool>(out var b) ? (b ? 1 : 0) : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? d : v.TryGetValue<decimal>(out var m) ? (double)m : null;

    // ---- writing ----
    /// `FieldEditor.write`: false = nothing changed. Null removes the key.
    public static bool Write(JsonObject owner, string name, JsonNode? value)
    {
        if (value is null) { if (!owner.ContainsKey(name)) return false; owner.Remove(name); return true; }
        if (owner.TryGetPropertyValue(name, out var current) && PyEquals(current, value)) return false;
        owner[name] = value.DeepClone(); return true;
    }

    /// `TextEditor._commit`: empty text removes the value; a bad value is refused with the reason. Returns the error text or null.
    public static string? CommitText(JsonObject owner, string name, Shape shape, string text, out bool changed)
    {
        changed = false;
        if (PyStrip(text).Length == 0) { changed = Write(owner, name, null); return null; }
        var (value, error) = ConvertScalar(text, shape);
        if (error is not null) return error.Contains("длительность") ? "Нужно: " + error : "Нужно целое число";
        changed = Write(owner, name, value); return null;
    }

    public static List<JsonNode?> AsList(JsonNode? value) => value is null ? new() : value is JsonArray a ? a.Select(x => x?.DeepClone()).ToList() : new() { value.DeepClone() };

    /// `store_list`: a listable field that held one bare value keeps being a bare value while it has one item (an untouched `"network": "tcp"` is not rewritten to `["tcp"]`); an empty list removes the key.
    public static void StoreList(JsonObject target, string key, IReadOnlyList<JsonNode?> items, Shape shape)
    {
        if (items.Count == 0) { target.Remove(key); return; }
        target.TryGetPropertyValue(key, out var previous);
        if (shape.Listable && items.Count == 1 && previous is not null && previous is not JsonArray) { target[key] = items[0]?.DeepClone(); return; }
        target[key] = new JsonArray(items.Select(i => i?.DeepClone()).ToArray());
    }

    /// `ListEditor._commit`: values of a listable field, one per line (commas and spaces too for domains, addresses and ports); a value that does not fit is not saved, the reason is returned. Null = stored.
    public static string? CommitList(JsonObject owner, string name, Shape shape, string text, out bool changed)
    {
        changed = false; var itemShape = shape.Item ?? shape; var items = new List<JsonNode?>();
        foreach (var raw in ListValues.SplitValues(name, text))
        {
            var (value, problem) = ListValues.NormalizeValue(name, raw); JsonNode? item = null; string? failure = null;
            if (problem.Length > 0) failure = problem; else { var (v, error) = ConvertScalar(value, itemShape); if (error is not null) failure = ""; else item = v; }
            if (failure is not null) return failure.Length > 0 ? failure : $"Не подходит значение: {raw}";
            if (!items.Any(x => PyEquals(x, item))) items.Add(item);
        }
        var before = owner.TryGetPropertyValue(name, out var b) ? b?.ToJsonString() : null; StoreList(owner, name, items, shape);
        changed = (owner.TryGetPropertyValue(name, out var a) ? a?.ToJsonString() : null) != before; return null;
    }

    /// The choices of a list of enum values or tags: the schema's own, plus what the file holds that the schema does not know.
    public static List<JsonNode?> ChoiceValues(Shape shape, Func<string, IReadOnlyList<string>> tags, JsonNode? current)
    {
        var item = shape.Item ?? shape; var choices = item.TagRef is not null ? tags(item.TagRef).Select(t => (JsonNode?)JsonValue.Create(t)).ToList() : item.EnumValues.Select(v => v?.DeepClone()).ToList();
        foreach (var value in AsList(current)) if (!choices.Any(c => PyEquals(c, value))) choices.Add(value);
        return choices;
    }

    /// `ChoiceListEditor._commit`.
    public static void CommitChoices(JsonObject owner, string name, Shape shape, IReadOnlyList<JsonNode?> chosen) => StoreList(owner, name, chosen, shape);

    /// `JsonEditor._commit`: raw native JSON for maps, arrays of objects and untyped fields. Null = stored; empty text removes the value.
    public static string? CommitJson(JsonObject owner, string name, string text, out bool changed)
    {
        changed = false; var trimmed = PyStrip(text);
        if (trimmed.Length == 0) { changed = Write(owner, name, null); return null; }
        JsonNode? value;
        try { value = JsonNode.Parse(trimmed); }
        catch (JsonException e) { return $"JSON: {e.Message.Split('.')[0]} (строка {(e.LineNumber ?? 0) + 1})"; }
        if (value is null) { changed = Write(owner, name, null); return null; }   // `null` removes the field: there is no JSON null in the document model
        changed = Write(owner, name, value); return null;
    }

    /// `UnionEditor._switch`: «string | object» fields (`domain_resolver`): short <-> detailed form, carrying the value over when the object has a single required field.
    public static void UnionSwitch(JsonObject owner, string name, Shape shape)
    {
        var objectAlt = shape.Alts.FirstOrDefault(a => a.Kind == "object"); owner.TryGetPropertyValue(name, out var current);
        var required = ((objectAlt?.Node?["required"] as JsonArray) ?? new JsonArray()).Select(r => r?.ToString() ?? "").ToList(); string? key = required.Count == 1 ? required[0] : null;
        if (current is JsonObject dict)
        {
            JsonNode? carried = key is not null && key.Length > 0 && dict.TryGetPropertyValue(key, out var inner) && inner is not null ? inner.DeepClone() : JsonValue.Create("");
            if (Falsy(carried)) owner.Remove(name); else owner[name] = carried;
        }
        else owner[name] = key is not null && key.Length > 0 && current is not null ? new JsonObject { [key] = current.DeepClone() } : new JsonObject();
    }

    static bool Falsy(JsonNode? n) => n switch { null => true, JsonArray a => a.Count == 0, JsonObject o => o.Count == 0, JsonValue v when v.TryGetValue<bool>(out var b) => !b, JsonValue v when v.TryGetValue<string>(out var s) => s.Length == 0, JsonValue v when v.TryGetValue<long>(out var l) => l == 0, JsonValue v when v.TryGetValue<double>(out var d) => d == 0, _ => false };

    /// The value a field gets when it is added by hand (`_default_value` of `form.py`); null = nothing is written until the person types something.
    public static JsonNode? DefaultValue(SchemaField f)
    {
        var s = f.Shape;
        if (s.Kind == "bool") return JsonValue.Create(true);
        if (s.Kind == "enum" && s.EnumValues.Count > 0 && !s.Listable) return s.EnumValues[0]?.DeepClone();
        if (s.Kind == "object" && !s.Listable) return new JsonObject();
        if (s.Kind == "array" && s.Item is { Kind: "object" }) return new JsonArray();
        return null;
    }
}
