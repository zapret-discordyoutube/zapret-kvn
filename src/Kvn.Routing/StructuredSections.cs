using System.Text.Json.Nodes;
namespace Kvn.Routing;

/// The helpers of the structured routing pages (port of the pure functions of `ui/singbox/sections.py` and `lists.py`): tags that do not collide, who refers to a tag, what is wrong with a rule's conditions, what a new item of
/// each kind looks like and which kinds are offered.
public static class StructuredSections
{
    /// The tags already in a user's list. A hand-edited config may hold anything under `tag` (a list, an object): only text can collide with a new tag.
    static HashSet<string> ExistingTags(JsonArray items) => items.OfType<JsonObject>().Select(o => o["tag"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(s => s is not null).Select(s => s!).ToHashSet();

    public static string UniqueTag(string baseTag, JsonArray items)
    {
        var existing = ExistingTags(items); if (!existing.Contains(baseTag)) return baseTag;
        int index = 2; while (existing.Contains($"{baseTag}-{index}")) index++; return $"{baseTag}-{index}";
    }

    /// How often `tag` is referenced by other parts of the document (`own` is the item itself, by identity: its own `tag` field is not a reference).
    public static int CountReferences(JsonNode? document, string tag, JsonNode? own)
    {
        int total = 0;
        void Walk(JsonNode? node, string? key)
        {
            if (ReferenceEquals(node, own) && own is not null) return;
            switch (node)
            {
                case JsonObject o: foreach (var kv in o) Walk(kv.Value, kv.Key); break;
                case JsonArray a: foreach (var child in a) Walk(child, key); break;
                case JsonValue v when v.TryGetValue<string>(out var s) && s == tag && key != "tag": total++; break;
            }
        }
        Walk(document, null); return total;
    }

    /// Why deleting this tagged item would break the core or the launch ("" = nothing in the way).
    public static string ReferenceWarning(JsonObject document, JsonObject item, string noun, string section = "")
    {
        if (item["tag"] is not JsonValue tv || !tv.TryGetValue<string>(out var tag)) return "";
        var problems = new List<string>();
        var required = RouteDocument.LaunchRequired(section, tag); if (required.Length > 0) problems.Add($"{required} Без него подключение не запустится.");
        int count = CountReferences(document, tag, item); if (count > 0) problems.Add($"На {noun} «{tag}» ссылаются другие места конфига ({count}). Пока ссылки не убраны, ядро не запустит такой конфиг.");
        return string.Join("\n\n", problems);
    }

    /// The first thing wrong with the conditions of a rule, or "".
    public static string RuleConditionCheck(JsonObject rule)
    {
        var ignored = Catalog.ActionKeys.Concat(new[] { "type", "invert" }).ToHashSet();
        if (rule["type"]?.ToString() == "logical") return rule["rules"] is JsonArray { Count: > 0 } ? "" : "Добавьте вложенные правила — пустое логическое правило ядро не примет.";
        if (!rule.Any(kv => !ignored.Contains(kv.Key))) return "Добавьте хотя бы одно условие. Для всего остального трафика используйте «Если ничего не подошло» на странице правил.";
        foreach (var key in ListValues.TokenFields.OrderBy(k => k, StringComparer.Ordinal))
        {
            var problems = ListValues.ValueProblems(key, Catalog.AsList(rule[key]).Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? (object?)s : x?.ToString()));
            if (problems.Count > 0) return $"{Catalog.FieldLabel(key)}: {problems[0]}";
        }
        return "";
    }

    /// The kinds offered by «add»: the common ones first, the rest of the kinds the schema knows under «Другие типы».
    public static List<(string Label, string Submenu)> TypeOptions(SingboxSchema schema, JsonObject node, IEnumerable<string> common)
    {
        var variants = schema.Variants(node).Select(v => v.Value).ToList(); var options = common.Where(variants.Contains).Select(v => (v, "")).ToList();
        options.AddRange(variants.Where(v => !common.Contains(v)).Select(v => (v, "Другие типы"))); return options;
    }

    public static readonly string[] DnsServerKinds = { "udp", "tcp", "tls", "https", "quic", "h3", "local", "fallback", "hosts", "fakeip" };
    public static readonly string[] OutboundKinds = { "direct", "block", "selector", "urltest", "socks", "http", "shadowsocks", "vless", "vmess", "trojan", "hysteria2", "tuic" };
    public static readonly string[] EndpointKinds = { "wireguard", "warp" };
    public static readonly string[] InboundKinds = { "tun", "mixed", "socks", "http", "direct" };

    /// The outbound a new rule goes to: `proxy`, else `direct`, else the first one.
    public static string DefaultOutbound(JsonObject document) { var outbounds = RouteDocument.Tags(document, "outbound"); foreach (var p in new[] { "proxy", "direct" }) if (outbounds.Contains(p)) return p; return outbounds.Count > 0 ? outbounds[0] : "direct"; }

    // ---- new items ----
    public static JsonObject NewRule(JsonObject document) => new() { ["action"] = "route", ["outbound"] = DefaultOutbound(document) };
    public static JsonObject NewLogicalRule(JsonObject document) => new() { ["type"] = "logical", ["mode"] = "or", ["rules"] = new JsonArray(), ["action"] = "route", ["outbound"] = DefaultOutbound(document) };
    public static JsonObject NewDnsRule(JsonObject document) { var servers = RouteDocument.Tags(document, "dns_server"); return new JsonObject { ["action"] = "route", ["server"] = servers.Count > 0 ? servers[0] : "" }; }
    public static JsonObject NewLogicalDnsRule(JsonObject document) { var r = NewDnsRule(document); var logical = new JsonObject { ["type"] = "logical", ["mode"] = "or", ["rules"] = new JsonArray() }; foreach (var kv in r) logical[kv.Key] = kv.Value?.DeepClone(); return logical; }
    public static JsonObject NewRuleSet(string kind, JsonObject document)
    {
        var tag = UniqueTag("new-set", RouteDocument.SectionItems(document, "route", "rule_set"));
        return kind switch { "local" => new JsonObject { ["type"] = "local", ["tag"] = tag, ["format"] = "binary", ["path"] = "" }, "remote" => new JsonObject { ["type"] = "remote", ["tag"] = tag, ["format"] = "binary", ["url"] = "" }, _ => new JsonObject { ["type"] = "inline", ["tag"] = tag, ["rules"] = new JsonArray() } };
    }
    public static JsonObject NewDnsServer(string kind, JsonObject document) => new() { ["type"] = kind, ["tag"] = UniqueTag($"dns-{kind}", RouteDocument.SectionItems(document, "dns", "servers")) };
    public static JsonObject NewTagged(string kind, string section, JsonObject document) => new() { ["type"] = kind, ["tag"] = UniqueTag(kind, RouteDocument.SectionItems(document, section)) };
    public static JsonObject NewInbound(string kind, JsonObject document)
    {
        var item = new JsonObject { ["type"] = kind, ["tag"] = UniqueTag($"{kind}-in", RouteDocument.SectionItems(document, "inbounds")) };
        if (kind == "tun") { item["address"] = new JsonArray("172.19.0.1/30"); item["auto_route"] = true; item["stack"] = "mixed"; }
        return item;
    }
}
