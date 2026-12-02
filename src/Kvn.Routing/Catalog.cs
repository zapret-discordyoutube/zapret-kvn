using System.Text.Json.Nodes;
namespace Kvn.Routing;

/// The wording of the routing pages (port of the functions of `singbox_config/catalog.py`; the label tables are generated into CatalogData.cs from the Python source).
public static partial class Catalog
{
    public static string FieldLabel(string name) => FieldLabels.TryGetValue(name, out var l) ? l : name;
    public static string EnumLabel(string field, string value) => field == "type" && TypeLabels.TryGetValue(value, out var t) ? t : EnumLabels.TryGetValue(field, out var table) && table.TryGetValue(value, out var l) ? l : value;
    /// Fields shown up front (in this order) even while empty; the rest is added through «Добавить параметр». `context` names the editor (`rule`, `outbound`...), the discriminators extend it (`rule.action:route`).
    public static List<string> PinnedFields(string context, IReadOnlyDictionary<string, string>? discriminators = null)
    {
        var result = new List<string>(PinnedFieldTable.TryGetValue(context, out var basic) ? basic : Array.Empty<string>());
        foreach (var (key, value) in discriminators ?? new Dictionary<string, string>())
            if (PinnedFieldTable.TryGetValue($"{context}.{key}:{value}", out var more)) foreach (var name in more) if (!result.Contains(name)) result.Add(name);
        return result;
    }

    public static string OutboundLabel(string tag) => OutboundTagLabels.TryGetValue(tag, out var l) ? $"{l} · {tag}" : tag;

    /// A native Listable value as a list.
    public static List<JsonNode?> AsList(JsonNode? value) => value is null ? new() : value is JsonArray a ? a.ToList() : new() { value };

    static string ValuesText(IReadOnlyList<string> values, int limit = 2) { var shown = string.Join(", ", values.Take(limit)); int rest = values.Count - limit; return rest > 0 ? $"{shown} +{rest}" : shown; }

    /// A short description of what a (route or DNS) rule matches.
    public static string MatchSummary(JsonNode? ruleNode)
    {
        if (ruleNode is not JsonObject rule) return "?";
        if (rule["type"]?.ToString() == "logical")
        {
            var nested = (rule["rules"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList(); var joiner = rule["mode"]?.ToString() == "and" ? " И " : " ИЛИ ";
            var text = nested.Count > 0 ? string.Join(joiner, nested.Select(i => $"({MatchSummary(i)})")) : "пусто"; return Truthy(rule["invert"]) ? $"НЕ {text}" : text;
        }
        var parts = new List<string>();
        foreach (var key in SummaryFields)
        {
            var values = AsList(rule[key]).Select(x => x?.ToString() ?? "").ToList(); if (values.Count == 0) continue; var label = SummaryShort[key];
            if (key == "process_path_regex") { var shown = values.Select(v => SimpleRule.ProcessDisplay(v)).ToList(); if (shown.All(s => s is not null && s.Length > 0)) { values = shown.Select(s => s!).ToList(); label = "процессы"; } }
            parts.Add($"{label}: {ValuesText(values)}");
        }
        if (Truthy(rule["ip_is_private"])) parts.Add("локальные адреса");
        if (Truthy(rule["source_ip_is_private"])) parts.Add("источник локальный");
        if (parts.Count == 0)
        {
            var known = new HashSet<string> { "type", "invert", "action", "outbound", "server" }; var others = rule.Select(kv => kv.Key).Where(k => !known.Contains(k) && !ActionKeys.Contains(k)).ToList();
            parts.Add(others.Count > 0 ? string.Join(", ", others.Take(2).Select(FieldLabel)) : "любой трафик");
        }
        var summary = string.Join(" · ", parts.Take(3)) + (parts.Count > 3 ? " · …" : ""); return Truthy(rule["invert"]) ? $"НЕ ({summary})" : summary;
    }
    static bool Truthy(JsonNode? n) => n is JsonValue v && (v.TryGetValue<bool>(out var b) ? b : v.TryGetValue<string>(out var s) && s.Length > 0);

    public static string ActionSummary(JsonNode? ruleNode, bool dns = false)
    {
        if (ruleNode is not JsonObject rule) return ""; var action = rule["action"]?.ToString() is { Length: > 0 } a ? a : "route";
        if (action == "route") return dns ? $"→ {rule["server"]?.ToString() ?? "?"}" : $"→ {OutboundLabel(rule["outbound"]?.ToString() ?? "?")}";
        if (action == "reject") return "✕ " + (rule["method"]?.ToString() == "drop" ? "отбросить" : "заблокировать");
        return EnumLabel("action", action);
    }
}
