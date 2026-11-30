using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Editor;

/// What one JSON Schema alternative says about a value, with `$ref`, `allOf`, `anyOf` and `oneOf` already worked out. A schema node becomes a list of these: the value has to fit one of them.
public sealed class SchemaView
{
    public HashSet<string>? Types;                                   // null: any type
    public Dictionary<string, JsonNode> Props = new(); public List<string> PropOrder = new(); public HashSet<string> Required = new();
    public bool Closed; public JsonNode? Additional;                  // unknown properties are an error / are checked against `Additional`
    public List<JsonNode?> Enum = new(); public JsonNode? Const; public bool HasConst;
    public double? Min, Max; public string? Pattern; public JsonNode? Items; public string? TagRef;
}

/// A JSON language driven by a JSON Schema: colours as plain JSON, errors from the syntax and from the schema (type, allowed values, range, required and unknown fields), completion of keys and values (also of tags other parts of the text define) and a one-line description of the field under the mouse. The editor itself knows nothing of it.
public sealed class JsonSchemaLanguage : IEditorLanguage
{
    readonly JsonObject _root; readonly Dictionary<JsonNode, List<SchemaView>> _memo = new(ReferenceEqualityComparer.Instance);
    public string Name { get; } public string? CommentPrefix => null;

    public JsonSchemaLanguage(string name, JsonObject schema) { Name = name; _root = schema; }
    public static JsonSchemaLanguage FromText(string name, string schemaJson) => new(name, (JsonObject)JsonNode.Parse(schemaJson)!);

    static readonly Lazy<JsonSchemaLanguage> _singbox = new(() =>
    {
        using var s = typeof(JsonSchemaLanguage).Assembly.GetManifestResourceStream("singbox-schema.json") ?? throw new InvalidOperationException("the sing-box schema is not embedded");
        using var r = new StreamReader(s, Encoding.UTF8); return FromText("singbox", r.ReadToEnd());
    });
    /// The schema of the pinned sing-box core (embedded in the app).
    public static JsonSchemaLanguage SingBox => _singbox.Value;

    public IReadOnlyList<Token> Tokenize(string line) => JsonLanguage.Instance.Tokenize(line);

    // ---------------------------------------------------------------- schema -> views
    JsonNode? Resolve(JsonNode? s)
    {
        for (int hop = 0; hop < 20 && s is JsonObject o && o["$ref"] is JsonValue v && v.TryGetValue<string>(out var r); hop++)
        {
            if (!r.StartsWith("#/", StringComparison.Ordinal)) return null; JsonNode? at = _root;
            foreach (var part in r[2..].Split('/')) at = at is JsonObject ao ? ao[part.Replace("~1", "/").Replace("~0", "~")] : null;
            s = at;
        }
        return s;
    }

    List<SchemaView> Expand(JsonNode? schema, int depth = 0)
    {
        if (schema is null || depth > 12) return new() { new SchemaView() };
        if (_memo.TryGetValue(schema, out var cached)) return cached;
        var node = Resolve(schema); List<SchemaView> result;
        if (node is not JsonObject o) result = new() { new SchemaView() };
        else
        {
            var own = Own(o); result = new() { own };
            if (o["allOf"] is JsonArray all) foreach (var part in all) result = Cross(result, Expand(part, depth + 1).Select(v => { var c = Clone(v); c.Closed = false; return c; }).ToList());
            var alt = o["anyOf"] as JsonArray ?? o["oneOf"] as JsonArray;
            if (alt is not null) { var alts = new List<SchemaView>(); foreach (var a in alt) alts.AddRange(Expand(a, depth + 1)); result = Cross(result, alts); }
        }
        if (ReferenceEquals(node, schema) || schema is JsonObject) _memo[schema] = result;
        return result;
    }

    static SchemaView Own(JsonObject o)
    {
        var v = new SchemaView();
        if (o["type"] is JsonValue t && t.TryGetValue<string>(out var one)) v.Types = new() { one };
        else if (o["type"] is JsonArray ta) v.Types = ta.Select(x => x?.GetValue<string>() ?? "").ToHashSet();
        if (o["properties"] is JsonObject props) foreach (var kv in props) { v.Props[kv.Key] = kv.Value!; v.PropOrder.Add(kv.Key); }
        if (o["required"] is JsonArray req) foreach (var r in req) v.Required.Add(r!.GetValue<string>());
        v.Additional = o["additionalProperties"] is JsonObject ap ? ap : null;
        v.Closed = (o["additionalProperties"] is JsonValue av && av.TryGetValue<bool>(out var b) && !b) || (o["unevaluatedProperties"] is JsonValue uv && uv.TryGetValue<bool>(out var ub) && !ub);
        if (o["enum"] is JsonArray en) v.Enum.AddRange(en.Select(x => x?.DeepClone()));
        if (o.ContainsKey("const")) { v.HasConst = true; v.Const = o["const"]?.DeepClone(); }
        v.Min = Num(o["minimum"]); v.Max = Num(o["maximum"]); v.Pattern = o["pattern"] is JsonValue pv && pv.TryGetValue<string>(out var p) ? p : null; v.Items = o["items"] as JsonObject;
        v.TagRef = o["x-tag-reference"] is JsonValue tv && tv.TryGetValue<string>(out var tag) ? tag : null;
        return v;
    }
    static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    static SchemaView Clone(SchemaView a) => new()
    {
        Types = a.Types is null ? null : new(a.Types), Props = new(a.Props), PropOrder = new(a.PropOrder), Required = new(a.Required), Closed = a.Closed, Additional = a.Additional,
        Enum = new(a.Enum), Const = a.Const, HasConst = a.HasConst, Min = a.Min, Max = a.Max, Pattern = a.Pattern, Items = a.Items, TagRef = a.TagRef,
    };

    static List<SchemaView> Cross(List<SchemaView> left, List<SchemaView> right)
    {
        var all = new List<SchemaView>();
        foreach (var a in left) foreach (var b in right) { all.Add(Merge(a, b)); if (all.Count >= 96) return all; }
        return all;
    }

    static SchemaView Merge(SchemaView a, SchemaView b)
    {
        var m = Clone(a);
        if (b.Types is not null) { if (m.Types is null) m.Types = new(b.Types); else { var both = m.Types.Intersect(b.Types).ToHashSet(); m.Types = both.Count > 0 ? both : new(b.Types); } }
        foreach (var k in b.PropOrder) if (!m.Props.ContainsKey(k)) { m.Props[k] = b.Props[k]; m.PropOrder.Add(k); }
        m.Required.UnionWith(b.Required); m.Closed |= b.Closed; m.Additional ??= b.Additional; if (b.Enum.Count > 0 && m.Enum.Count == 0) m.Enum.AddRange(b.Enum);
        if (b.HasConst && !m.HasConst) { m.HasConst = true; m.Const = b.Const; }
        m.Min ??= b.Min; m.Max ??= b.Max; m.Pattern ??= b.Pattern; m.Items ??= b.Items; m.TagRef ??= b.TagRef; return m;
    }

    List<SchemaView> RootViews => Expand(_root);

    // Views of one property of an object that fits `views`; `null` schema of an unknown property is "anything".
    List<SchemaView> ChildViews(List<SchemaView> views, string key)
    {
        var found = new List<SchemaView>(); bool any = false;
        foreach (var v in views)
        {
            if (v.Props.TryGetValue(key, out var p)) { found.AddRange(Expand(p)); any = true; }
            else if (v.Additional is not null) { found.AddRange(Expand(v.Additional)); any = true; }
        }
        return any ? found : new List<SchemaView>();
    }

    List<SchemaView> ItemViews(List<SchemaView> views)
    {
        var found = new List<SchemaView>(); foreach (var v in views) if (v.Items is not null) found.AddRange(Expand(v.Items)); return found;
    }

    /// The alternatives that an object with this `type` (or `action`) value can still be; all of them when the object names none.
    List<SchemaView> Narrow(List<SchemaView> views, JNode n)
    {
        if (n.Kind != JKind.Object || views.Count < 2) return views;
        var keep = views;
        foreach (var disc in new[] { "type", "action" })
        {
            var member = n.Members.FirstOrDefault(m => m.Key.Text == disc && m.Value is { Kind: JKind.String, Closed: true }); if (member is null) continue;
            var value = member.Value!.Text; var matching = keep.Where(v => v.Props.TryGetValue(disc, out var p) && Expand(p).Any(pv => Allows(pv, value))).ToList();
            if (matching.Count > 0) keep = matching;
        }
        return keep;
    }
    static bool Allows(SchemaView v, string text) => v.HasConst ? v.Const is JsonValue c && c.TryGetValue<string>(out var s) && s == text : v.Enum.Count > 0 ? v.Enum.Any(e => e is JsonValue ev && ev.TryGetValue<string>(out var s) && s == text) : false;

    List<SchemaView> ViewsOf(JNode n)
    {
        if (n.Parent is null) return RootViews;
        var parent = n.Parent; var pv = Narrow(ViewsOf(parent), parent);
        if (parent.Kind == JKind.Object) { var member = parent.Members.FirstOrDefault(m => ReferenceEquals(m.Value, n)); return member is null ? new() : ChildViews(pv, member.Key.Text); }
        if (parent.Kind == JKind.Array) return ItemViews(pv);
        return new();
    }

    // ---------------------------------------------------------------- positions
    static int[] LineStarts(string text) { var starts = new List<int> { 0 }; for (int i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1); return starts.ToArray(); }
    static (int Line, int Col) At(int[] starts, int offset) { int lo = 0, hi = starts.Length - 1; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (starts[mid] <= offset) lo = mid; else hi = mid - 1; } return (lo, offset - starts[lo]); }
    static int OffsetOf(TextBuffer buffer, TextPos p) { int o = 0; for (int i = 0; i < p.Line; i++) o += buffer.Line(i).Length + 1; return o + p.Col; }

    // ---------------------------------------------------------------- errors
    public IReadOnlyList<Diagnostic> Diagnose(TextBuffer buffer)
    {
        var text = buffer.Text; if (text.Trim().Length == 0) return Array.Empty<Diagnostic>();
        var syntax = JsonLanguage.Instance.Diagnose(buffer); if (syntax.Count > 0) return syntax;
        var tree = JsonTree.Parse(text); if (tree is null) return Array.Empty<Diagnostic>();
        var found = new List<(int Start, int End, string Message)>(); Validate(tree, RootViews, found, 0);
        var starts = LineStarts(text); var result = new List<Diagnostic>();
        foreach (var (s, e, msg) in found.OrderBy(f => f.Start).Take(200))
        {
            var (line, col) = At(starts, s); int endCol = At(starts, Math.Max(s, e)).Line == line ? At(starts, Math.Max(s, e)).Col : buffer.Line(line).Length;
            result.Add(new Diagnostic(line, col, Math.Max(col + 1, endCol), Severity.Error, msg));
        }
        return result;
    }

    void Validate(JNode n, List<SchemaView> views, List<(int, int, string)> sink, int depth)
    {
        if (views.Count == 0 || depth > 60) return;
        var cand = Narrow(views, n);
        if (cand.Count == 1) { One(n, cand[0], sink, depth); return; }
        List<(int, int, string)>? best = null;
        foreach (var v in cand) { var scratch = new List<(int, int, string)>(); One(n, v, scratch, depth); if (scratch.Count == 0) return; if (best is null || scratch.Count < best.Count) best = scratch; }
        if (best is not null) sink.AddRange(best);
    }

    static string TypeName(string t) => t switch { "string" => "строка", "integer" => "целое число", "number" => "число", "boolean" => "логическое значение (true или false)", "object" => "объект { }", "array" => "список [ ]", "null" => "null", _ => t };
    static bool TypeFits(JNode n, string t) => t switch
    {
        "object" => n.Kind == JKind.Object, "array" => n.Kind == JKind.Array, "string" => n.Kind == JKind.String, "boolean" => n.Kind == JKind.Bool, "null" => n.Kind == JKind.Null && n.Text == "null",
        "integer" => n.Kind == JKind.Number && (n.IsInteger || (double.TryParse(n.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d))),
        "number" => n.Kind == JKind.Number, _ => true,
    };

    static bool SameValue(JNode n, JsonNode? expected)
    {
        if (expected is not JsonValue v) return false;
        switch (n.Kind)
        {
            case JKind.String: return v.TryGetValue<string>(out var s) && s == n.Text;
            case JKind.Bool: return v.TryGetValue<bool>(out var b) && b == (n.Text == "true");
            case JKind.Number: return v.TryGetValue<double>(out var d) && double.TryParse(n.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x == d;
            case JKind.Null: return false;
            default: return false;
        }
    }
    static string Show(JsonNode? v) => v is JsonValue jv ? (jv.TryGetValue<string>(out var s) ? s.Length == 0 ? "\"\"" : s : v.ToJsonString()) : "null";

    void One(JNode n, SchemaView v, List<(int Start, int End, string Message)> sink, int depth)
    {
        if (v.Types is not null && !v.Types.Any(t => TypeFits(n, t))) { sink.Add((n.Start, Math.Max(n.Start + 1, n.Kind is JKind.Object or JKind.Array ? n.Start + 1 : n.End), "Здесь нужно: " + string.Join(" или ", v.Types.Select(TypeName)))); return; }
        if (v.HasConst && !SameValue(n, v.Const)) { sink.Add((n.Start, n.End, "Допустимо только значение: " + Show(v.Const))); return; }
        if (v.Enum.Count > 0 && n.Kind != JKind.Object && n.Kind != JKind.Array && !v.Enum.Any(e => SameValue(n, e))) { sink.Add((n.Start, n.End, "Допустимые значения: " + string.Join(", ", v.Enum.Take(10).Select(Show)) + (v.Enum.Count > 10 ? ", …" : ""))); return; }
        if (n.Kind == JKind.Number && double.TryParse(n.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num))
        {
            if (v.Min is { } lo && num < lo) sink.Add((n.Start, n.End, $"Не меньше {lo:0.###}")); else if (v.Max is { } hi && num > hi) sink.Add((n.Start, n.End, $"Не больше {hi:0.###}"));
        }
        if (n.Kind == JKind.String && v.Pattern is not null) { try { if (!Regex.IsMatch(n.Text, v.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50))) sink.Add((n.Start, n.End, "Неверный формат значения")); } catch (RegexMatchTimeoutException) { } catch (ArgumentException) { } }
        if (n.Kind == JKind.Object)
        {
            var seen = new HashSet<string>();
            foreach (var m in n.Members)
            {
                if (!seen.Add(m.Key.Text)) { sink.Add((m.Key.Start, m.Key.End, $"Поле «{m.Key.Text}» повторяется")); continue; }
                JsonNode? schema = v.Props.TryGetValue(m.Key.Text, out var p) ? p : v.Additional;
                if (schema is null) { if (v.Closed) sink.Add((m.Key.Start, m.Key.End, $"Неизвестное поле «{m.Key.Text}»")); continue; }
                if (m.Value is not null) Validate(m.Value, Expand(schema), sink, depth + 1);
            }
            if (n.Closed) foreach (var req in v.Required) if (!seen.Contains(req)) sink.Add((n.Start, n.Start + 1, $"Нет обязательного поля «{req}»"));
        }
        else if (n.Kind == JKind.Array && v.Items is not null) { var iv = Expand(v.Items); foreach (var item in n.Items) Validate(item, iv, sink, depth + 1); }
    }

    // ---------------------------------------------------------------- description
    public string? Describe(TextBuffer buffer, TextPos pos)
    {
        var text = buffer.Text; var tree = JsonTree.Parse(text); if (tree is null) return null; int off = OffsetOf(buffer, pos);
        var hit = Find(tree, off, includeEnd: true); if (hit is null) return null;
        string? name = null; List<SchemaView> views;
        if (hit.Kind == JKind.String && hit.Parent is { Kind: JKind.Object } po && po.Members.FirstOrDefault(m => ReferenceEquals(m.Key, hit)) is { } km) { name = km.Key.Text; views = ChildViews(Narrow(ViewsOf(po), po), name); }
        else views = ViewsOf(hit);
        if (views.Count == 0) return null;
        var sb = new StringBuilder(); if (name is not null) sb.Append(name).Append(": ");
        var types = views.SelectMany(v => v.Types ?? new HashSet<string>()).Distinct().Select(TypeName).ToList(); sb.Append(types.Count > 0 ? string.Join(" или ", types) : "любое значение");
        var enums = views.SelectMany(v => v.HasConst ? new List<JsonNode?> { v.Const } : v.Enum).Select(Show).Distinct().ToList(); if (enums.Count > 0) sb.Append("; допустимо: ").Append(string.Join(", ", enums.Take(12))).Append(enums.Count > 12 ? ", …" : "");
        var min = views.Select(v => v.Min).FirstOrDefault(x => x.HasValue); var max = views.Select(v => v.Max).FirstOrDefault(x => x.HasValue); if (min.HasValue || max.HasValue) sb.Append($"; от {(min.HasValue ? min.Value.ToString("0.###") : "…")} до {(max.HasValue ? max.Value.ToString("0.###") : "…")}");
        var req = views.SelectMany(v => v.Required).Distinct().ToList(); if (hit.Kind == JKind.Object && req.Count > 0) sb.Append("; обязательные поля: ").Append(string.Join(", ", req));
        return sb.ToString();
    }

    static JNode? Find(JNode n, int off, bool includeEnd)
    {
        if (off < n.Start || off > n.End || (!includeEnd && off == n.End)) return null;
        if (n.Kind == JKind.Object) foreach (var m in n.Members) { if (off >= m.Key.Start && off <= m.Key.End) return m.Key; if (m.Value is { } v && Find(v, off, includeEnd) is { } r) return r; }
        if (n.Kind == JKind.Array) foreach (var item in n.Items) if (Find(item, off, includeEnd) is { } r) return r;
        return n;
    }

    // ---------------------------------------------------------------- completion
    public const char Caret = '\u0001';   // inside an `InsertText` it marks where the caret goes after the text is put in

    enum Where { KeyString, KeyBody, ValueString, ValueBare, ValueMissing, ArrayBody }
    sealed record Ctx(Where Where, JNode Container, JMember? Member, JNode? Node, int ReplaceStart, int ReplaceEnd, bool NeedsClosingQuote, bool ColonFollows);

    public Completion? Complete(TextBuffer buffer, TextPos caret, bool explicitRequest)
    {
        var text = buffer.Text; var tree = JsonTree.Parse(text); if (tree is null) return null; int off = OffsetOf(buffer, caret);
        var ctx = Locate(tree, text, off); if (ctx is null) return null;
        var starts = LineStarts(text); var (line, startCol) = At(starts, ctx.ReplaceStart); var (endLine, endCol) = At(starts, ctx.ReplaceEnd); if (endLine != line) return null;
        string prefix = text[ctx.ReplaceStart..Math.Min(off, ctx.ReplaceEnd)]; if (prefix.StartsWith('"')) prefix = prefix[1..];
        var items = ctx.Where is Where.KeyString or Where.KeyBody ? KeyItems(ctx, text) : ValueItems(ctx, tree);
        var filtered = items.Where(i => prefix.Length == 0 || i.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        if (filtered.Count == 0 || (!explicitRequest && prefix.Length == 0 && ctx.Where is Where.KeyBody)) return null;
        return new Completion(line, startCol, endCol, filtered);
    }

    Ctx? Locate(JNode root, string text, int off)
    {
        var node = root;
        while (true)
        {
            if (node.Kind == JKind.Object)
            {
                JNode? inner = null;
                for (int k = 0; k < node.Members.Count; k++)
                {
                    var m = node.Members[k]; var key = m.Key; int contentEnd = key.Closed ? key.End - 1 : key.End;
                    if (off > key.Start && off <= contentEnd)
                    {
                        bool colon = m.Colon >= 0; return new Ctx(Where.KeyString, node, m, key, key.Start + 1, colon && key.Closed ? contentEnd : key.End, !key.Closed, colon);   // without a colon the closing quote is replaced too: the item brings `": `
                    }
                    if (m.Value is { } v)
                    {
                        if (v.Kind is JKind.Object or JKind.Array) { if (off > v.Start && (off < v.End || !v.Closed)) { inner = v; break; } }
                        else if (v.Kind == JKind.String) { int ce = v.Closed ? v.End - 1 : v.End; if (off > v.Start && off <= ce) return new Ctx(Where.ValueString, node, m, v, v.Start + 1, ce, !v.Closed, false); }
                        else if (off >= v.Start && off <= v.End) return new Ctx(Where.ValueBare, node, m, v, v.Start, v.End, false, false);
                    }
                    else if (m.Colon >= 0 && off > m.Colon)
                    {
                        int limit = k + 1 < node.Members.Count ? node.Members[k + 1].Key.Start : (node.Closed ? node.End - 1 : text.Length);
                        if (off <= limit) { int s = off; while (s > m.Colon + 1 && char.IsLetter(text[s - 1])) s--; return new Ctx(Where.ValueMissing, node, m, null, s, off, false, false); }
                    }
                }
                if (inner is not null) { node = inner; continue; }
                if (off > node.Start && (off < node.End || !node.Closed)) { int s = off; while (s > node.Start + 1 && char.IsLetter(text[s - 1])) s--; return new Ctx(Where.KeyBody, node, null, null, s, off, false, false); }
                return null;
            }
            if (node.Kind == JKind.Array)
            {
                JNode? inner = null;
                foreach (var item in node.Items)
                {
                    if (item.Kind is JKind.Object or JKind.Array) { if (off > item.Start && (off < item.End || !item.Closed)) { inner = item; break; } }
                    else if (item.Kind == JKind.String) { int ce = item.Closed ? item.End - 1 : item.End; if (off > item.Start && off <= ce) return new Ctx(Where.ValueString, node, null, item, item.Start + 1, ce, !item.Closed, false); }
                    else if (off >= item.Start && off <= item.End) return new Ctx(Where.ValueBare, node, null, item, item.Start, item.End, false, false);
                }
                if (inner is not null) { node = inner; continue; }
                if (off > node.Start && (off < node.End || !node.Closed)) { int s = off; while (s > node.Start + 1 && char.IsLetter(text[s - 1])) s--; return new Ctx(Where.ArrayBody, node, null, null, s, off, false, false); }
                return null;
            }
            return null;
        }
    }

    static string Skeleton(List<SchemaView> views)
    {
        var v = views.FirstOrDefault(); if (v is null) return "";
        if (v.Types is null) return "";
        if (v.Types.Contains("object")) return "{" + Caret + "}"; if (v.Types.Contains("array")) return "[" + Caret + "]";
        if (v.Types.Contains("boolean")) return "false"; if (v.Types.Contains("string")) return "\"" + Caret + "\"";
        return "";
    }

    IReadOnlyList<CompletionItem> KeyItems(Ctx ctx, string text)
    {
        var container = ctx.Container; var views = Narrow(ViewsOf(container), container); var present = container.Members.Where(m => !ReferenceEquals(m, ctx.Member)).Select(m => m.Key.Text).ToHashSet();
        var items = new List<CompletionItem>(); var done = new HashSet<string>();
        foreach (var v in views) foreach (var name in v.PropOrder)
        {
            if (present.Contains(name) || !done.Add(name)) continue;
            var child = ChildViews(new List<SchemaView> { v }, name); var types = child.SelectMany(c => c.Types ?? new HashSet<string>()).Distinct().Select(TypeName).ToList();
            string detail = (v.Required.Contains(name) ? "обязательное · " : "") + (types.Count > 0 ? string.Join(" или ", types) : "любое значение");
            string insert;
            if (ctx.Where == Where.KeyString) insert = ctx.ColonFollows ? name : name + "\": " + Skeleton(child);
            else insert = "\"" + name + "\": " + Skeleton(child);
            items.Add(new CompletionItem(name, insert, detail, "property"));
        }
        return items;
    }

    IReadOnlyList<CompletionItem> ValueItems(Ctx ctx, JNode tree)
    {
        List<SchemaView> views;
        if (ctx.Where == Where.ArrayBody || (ctx.Member is null && ctx.Container.Kind == JKind.Array)) views = ItemViews(Narrow(ViewsOf(ctx.Container), ctx.Container));
        else { var cv = Narrow(ViewsOf(ctx.Container), ctx.Container); views = ChildViews(cv, ctx.Member!.Key.Text); }
        var items = new List<CompletionItem>(); var done = new HashSet<string>(); bool quoted = ctx.Where == Where.ValueString;
        void Add(string label, bool isString, string detail)
        {
            if (!done.Add(label)) return;
            string insert = isString ? (quoted ? Escape(label) + (ctx.NeedsClosingQuote ? "\"" : "") : "\"" + Escape(label) + "\"") : label; items.Add(new CompletionItem(label, insert, detail, "value"));
        }
        foreach (var v in views)
        {
            if (v.HasConst && v.Const is JsonValue cv2) Add(Show(cv2), cv2.TryGetValue<string>(out _), "значение");
            foreach (var e in v.Enum) if (e is JsonValue ev) Add(Show(ev), ev.TryGetValue<string>(out _), "значение");
            if (v.Types is not null && v.Types.Contains("boolean") && !quoted) { Add("true", false, "логическое значение"); Add("false", false, "логическое значение"); }
            if (v.TagRef is not null && (v.Types is null || v.Types.Contains("string"))) foreach (var tag in TagsOf(tree, v.TagRef)) Add(tag, true, "тег: " + v.TagRef);
            if (ctx.Where == Where.ArrayBody && v.Types is { } ts && !quoted) { if (ts.Contains("object")) Add("{ }", false, "объект"); }
        }
        return items.Select(i => i.Label == "{ }" ? i with { InsertText = "{" + Caret + "}" } : i).ToList();
    }
    static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// The tags that the text itself defines for a reference (`detour`, rule `outbound`, `inbound`, DNS `server`, rule sets).
    static IEnumerable<string> TagsOf(JNode root, string kind)
    {
        string[][] paths = kind switch
        {
            "outbound" => new[] { new[] { "outbounds" }, new[] { "endpoints" } },
            "inbound" => new[] { new[] { "inbounds" } },
            "dns_server" => new[] { new[] { "dns", "servers" } },
            "rule_set" => new[] { new[] { "route", "rule_set" } },
            "http_client" => new[] { new[] { "http_clients" } },
            "certificate_provider" => new[] { new[] { "certificate_providers" } },
            _ => Array.Empty<string[]>(),
        };
        foreach (var path in paths)
        {
            JNode? at = root;
            foreach (var step in path) at = at?.Kind == JKind.Object ? at.Members.FirstOrDefault(m => m.Key.Text == step)?.Value : null;
            if (at?.Kind != JKind.Array) continue;
            foreach (var item in at.Items) if (item.Kind == JKind.Object && item.Members.FirstOrDefault(m => m.Key.Text == "tag")?.Value is { Kind: JKind.String, Closed: true } t && t.Text.Length > 0) yield return t.Text;
        }
    }
}
