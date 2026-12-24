using System.Text.Json.Nodes;

namespace Kvn.Runtime;

/// The core's DNS has two modes, and one rule decides for all of them: a `strategy` inside ANY DNS rule turns on the old mode, deprecated in sing-box 1.14 and removed in 1.16, while `query_type`, `ip_version`,
/// `evaluate` or `match_response` in any rule forbid it. Both together stop the core at the start («Legacy `strategy` DNS rule action option is deprecated»). The general `dns.strategy` belongs to neither mode and stays.
/// This pass rewrites the RUNTIME copy only (the person's template is not changed), and only where the answers stay the same; what it cannot say exactly it leaves as it was.
public static class DnsRuleStrategy
{
    public sealed record Result(int Dropped, int Paired, int Left) { public bool Changed => Dropped + Paired > 0; }

    /// What a rule does, not what it matches: everything else of a rule is copied into its AAAA twin.
    static readonly HashSet<string> ActionKeys = new(StringComparer.Ordinal) { "action", "server", "strategy", "disable_cache", "disable_optimistic_cache", "rewrite_ttl", "client_subnet", "remove_client_subnet", "timeout", "speculative", "race" };

    public static Result Apply(JsonObject config)
    {
        if (config["dns"] is not JsonObject dns || dns["rules"] is not JsonArray rules) return new(0, 0, 0);
        var general = Strategy(dns["strategy"]); int dropped = 0;
        // The same words as the general strategy: the rule says nothing of its own.
        foreach (var rule in rules.OfType<JsonObject>()) if (rule.ContainsKey("strategy") && (Strategy(rule["strategy"]) is var own && (own.Length == 0 || own == general))) { rule.Remove("strategy"); dropped++; }
        var left = rules.OfType<JsonObject>().Where(r => r.ContainsKey("strategy")).ToList();
        if (left.Count == 0) return new(dropped, 0, 0);
        // A rule of its own family needs a condition on the query, and that condition closes the old mode for every rule: all of them must be able to follow.
        if (general is "ipv4_only" or "ipv6_only" || !left.All(CanPair) || rules.Any(NeedsOldMode) || !DomainSetsOnly(config, rules)) return new(dropped, 0, left.Count);
        foreach (var rule in left) { rules.Insert(rules.IndexOf(rule), Twin(rule)); rule.Remove("strategy"); }
        return new(dropped, left.Count, 0);
    }

    /// True when the names of `rule` get IPv4 answers only, however it is written: its own strategy, the general one, or the AAAA twin in front of it.
    public static bool AnswersIpv4Only(JsonObject config, JsonObject rule)
    {
        if (config["dns"] is not JsonObject dns || dns["rules"] is not JsonArray rules) return false;
        var own = Strategy(rule["strategy"]); if (own.Length > 0) return own == "ipv4_only";
        if (Strategy(dns["strategy"]) == "ipv4_only") return true;
        int at = rules.IndexOf(rule); var said = (JsonObject)rule.DeepClone(); said["strategy"] = "ipv4_only";
        return at > 0 && JsonNode.DeepEquals(rules[at - 1], Twin(said));
    }

    static string Strategy(JsonNode? value) => value?.ToString().Trim().ToLowerInvariant() is { Length: > 0 } s && s != "as_is" ? s : "";

    static bool CanPair(JsonObject rule) => Strategy(rule["strategy"]) is "ipv4_only" or "ipv6_only" && (rule["action"]?.ToString() ?? "route") == "route" && !rule.ContainsKey("query_type") && !rule.ContainsKey("ip_version");

    /// «The other family does not exist»: an empty successful answer, exactly what the strategy gave.
    static JsonObject Twin(JsonObject rule)
    {
        var family = new JsonArray(Strategy(rule["strategy"]) == "ipv6_only" ? "A" : "AAAA"); var match = new JsonObject();
        foreach (var kv in rule) if (!ActionKeys.Contains(kv.Key)) match[kv.Key] = kv.Value?.DeepClone();
        JsonObject twin;
        if (rule["type"]?.ToString() == "logical" || rule.ContainsKey("invert")) twin = new JsonObject { ["type"] = "logical", ["mode"] = "and", ["rules"] = new JsonArray(new JsonObject { ["query_type"] = family }, match) };   // inside the rule the condition would be inverted too
        else { twin = match; twin["query_type"] = family; }
        twin["action"] = "predefined"; twin["rcode"] = "NOERROR"; return twin;
    }

    /// Matching a rule by the ADDRESSES of the answer without `match_response` lives in the old mode only.
    static bool NeedsOldMode(JsonNode? node) => node is JsonObject rule && (rule["rule_set_ip_cidr_accept_empty"] is not null
        || rule["match_response"] is null && (rule["ip_cidr"] is not null || rule["ip_is_private"] is not null || rule["ip_accept_any"] is not null)
        || rule["rules"] is JsonArray inner && inner.Any(NeedsOldMode));

    /// A rule set of addresses is refused by the new mode; what is inside a binary set cannot be read here, so a set that does not say it holds names keeps the old mode.
    static bool DomainSetsOnly(JsonObject config, JsonArray rules)
    {
        var inline = ((config["route"] as JsonObject)?["rule_set"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(s => s["type"]?.ToString() is null or "" or "inline").Where(s => s["tag"] is not null).GroupBy(s => s["tag"]!.ToString()).ToDictionary(g => g.Key, g => g.First());
        return Sets(rules).All(tag => inline.TryGetValue(tag, out var set) ? !((set["rules"] as JsonArray)?.Any(HasAddresses) ?? false) : tag.StartsWith("geosite", StringComparison.OrdinalIgnoreCase));
    }

    static bool HasAddresses(JsonNode? node) => node is JsonObject rule && (rule["ip_cidr"] is not null || rule["rules"] is JsonArray inner && inner.Any(HasAddresses));

    static IEnumerable<string> Sets(JsonArray rules) => rules.OfType<JsonObject>().SelectMany(r => (r["rule_set"] switch { JsonArray a => a.Select(x => x?.ToString() ?? ""), JsonValue v => new[] { v.ToString() }, _ => Array.Empty<string>() }).Concat(r["rules"] is JsonArray inner ? Sets(inner) : Array.Empty<string>()));
}
