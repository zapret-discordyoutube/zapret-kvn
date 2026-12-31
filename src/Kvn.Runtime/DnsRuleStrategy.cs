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

    /// No rule holds the DNS of `config` in the core's old mode: a condition on the query may be added.
    public static bool NewMode(JsonObject config) => (config["dns"] as JsonObject)?["rules"] is not JsonArray rules || !rules.OfType<JsonObject>().Any(r => r.ContainsKey("strategy")) && !rules.Any(NeedsOldMode) && DomainSetsOnly(config, rules);

    /// The DNS servers of the services (`Kvn.Slots.SlotConfig`). Their rules follow the general word; when the start takes `ipv4_only` out for the programs, it gives the word back to these rules (`KeepServicesIpv4Only`):
    /// the server of a service may have no IPv6.
    public const string ServicePrefix = "zapret-slot-dns-";
    static bool OfService(JsonObject rule) => rule["server"]?.ToString().StartsWith(ServicePrefix, StringComparison.Ordinal) == true;

    /// Before the general `ipv4_only` goes out of a RUNTIME copy.
    public static void KeepServicesIpv4Only(JsonObject dns)
    {
        foreach (var rule in (dns["rules"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(OfService)) if (!rule.ContainsKey("strategy")) rule["strategy"] = "ipv4_only";
    }

    /// The SAVED template in the new form (owner 2026-12-25: convert once, keep a copy). The start gives the same answers with the setting «Адреса для приложений» on either value: a rule of a service loses the general word
    /// (`KeepServicesIpv4Only` gives it back when needed), a rule the person wrote gets the twin, because its own `ipv4_only` must outlive the general one. All or nothing: a mixture of both forms stops the core.
    /// Null = nothing to convert, or a rule that has no exact form in the new mode; the start goes on handling such a template as before.
    public static JsonObject? Saved(JsonObject template)
    {
        var config = (JsonObject)template.DeepClone(); if (config["dns"] is not JsonObject dns || dns["rules"] is not JsonArray rules) return null;
        var with = rules.OfType<JsonObject>().Where(r => r.ContainsKey("strategy")).ToList(); if (with.Count == 0) return null; var general = Strategy(dns["strategy"]);
        foreach (var rule in with) { var own = Strategy(rule["strategy"]); if (own.Length == 0 || own == general && (own != "ipv4_only" || OfService(rule))) rule.Remove("strategy"); }
        var left = with.Where(r => r.ContainsKey("strategy")).ToList(); if (left.Count == 0) return config;
        if (left.Any(OfService) || !left.All(CanPair) || rules.Any(NeedsOldMode) || !DomainSetsOnly(config, rules)) return null;
        foreach (var rule in left) { rules.Insert(rules.IndexOf(rule), Twin(rule)); rule.Remove("strategy"); }
        return config;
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
