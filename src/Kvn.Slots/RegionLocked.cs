using System.Text.Json.Nodes;
namespace Kvn.Slots;

/// ChatGPT, Claude and Gemini refuse a Russian address themselves: past the tunnel they never work, whatever the profile says about "the rest". Report of 2026-12-22 («приложение Gemini не хочет работать, в браузере всё нормально»):
/// gemini.google.com is in the blocked-sites set and always goes through the VPN, the names the program itself asks were in no list, so in a profile that sends the rest directly only the program broke.
/// Owner: «исправим, чтобы приложение всё чинило само». The names are one file for both apps (`shared/region-locked-domains.json`).
/// The user's file is not touched: the copy the core gets at launch is completed. What the user said wins: a rule that names the site, or the mode of the service on the page «Сервисы».
public static class RegionLocked
{
    static readonly Lazy<Dictionary<string, string[]>> Services = new(() =>
    {
        using var stream = typeof(RegionLocked).Assembly.GetManifestResourceStream("region-locked-domains.json") ?? throw new InvalidOperationException("region-locked-domains.json is not in the assembly");
        return JsonNode.Parse(stream)!["services"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
    });
    public static string[] Names(string service) => Services.Value[service];

    /// The config with every region-locked service led through the VPN; the same object when there is nothing to add. `note` = one line for the journal, empty when nothing changed.
    public static JsonObject Complete(JsonObject config, out string note)
    {
        note = "";
        if (config["outbounds"] is not JsonArray outbounds || !outbounds.OfType<JsonObject>().Any(o => SlotConfig.Str(o["tag"]) == SlotConfig.ProxyTag)) return config;
        var result = (JsonObject)config.DeepClone(); if (result["route"] is not JsonObject route || route["rules"] is not JsonArray rules) return config;
        // Only Russia goes through the VPN: the person is abroad on a Russian server, and there the VPN is what breaks these services.
        if (SlotConfig.Str(route["final"]) is { } final && final != SlotConfig.ProxyTag && rules.Any(r => SlotConfig.RoutesTo(r, SlotConfig.ProxyTag) && Items(r!["rule_set"]).Any(t => t is "geosite-category-ru" or "geoip-ru"))) return config;
        var inline = (route["rule_set"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(s => SlotConfig.Str(s["tag"]) is not null).GroupBy(s => SlotConfig.Str(s["tag"])!).ToDictionary(g => g.Key, g => (g.First()["rules"] as JsonArray ?? new JsonArray()).ToList());
        var dnsRules = (result["dns"] as JsonObject)?["rules"] as JsonArray; var added = new List<string>(); int topped = 0;
        foreach (var id in new[] { SlotCatalog.OpenAi, SlotCatalog.Anthropic, SlotCatalog.Gemini })
        {
            // The service has a mode of its own: its block keeps it, but it was written with the list of the day it was turned on.
            if (rules.Any(r => SlotConfig.RoutesTo(r, SlotConfig.SelectorTag(id)) || SlotConfig.RoutesTo(r, SlotConfig.AppTag(id))))
            {
                topped += TopUp(rules, r => SlotConfig.RoutesTo(r, SlotConfig.SelectorTag(id)) || SlotConfig.RoutesTo(r, SlotConfig.AppTag(id)), Names(id));
                if (dnsRules is not null) TopUp(dnsRules, r => SlotConfig.Str(r["server"]) == SlotConfig.DnsTag(id), Names(id));
            }
            else added.AddRange(Names(id).Where(n => !rules.Any(r => SaysOtherwise(r, n, inline))));
        }
        if (added.Count > 0)
        {
            rules.Insert(SlotConfig.RouteInsertIndex(rules), new JsonObject { ["domain_suffix"] = SlotConfig.Strings(added), ["action"] = "route", ["outbound"] = SlotConfig.ProxyTag });
            if (result["dns"] is JsonObject dns && SlotConfig.NodeDnsTag(dns) is { } server)
            {
                var list = dnsRules; if (list is null) dns["rules"] = list = new JsonArray();
                list.Insert(SlotConfig.NodeDnsIndex(dns, list), new JsonObject { ["domain_suffix"] = SlotConfig.Strings(added), ["action"] = "route", ["server"] = server });
            }
        }
        if (added.Count == 0 && topped == 0) return config;
        note = "ChatGPT, Claude и Gemini не работают с российского адреса, поэтому " + (added.Count > 0 ? "идут через VPN" : "их включённые сервисы дополнены") + $" (имён: {added.Count + topped})";
        return result;
    }

    static int TopUp(JsonArray rules, Func<JsonObject, bool> own, string[] names)
    {
        int count = 0;
        foreach (var rule in rules.OfType<JsonObject>().Where(own))
        {
            if (rule["domain_suffix"] is not JsonArray list) continue; var have = list.Select(SlotConfig.Str).ToHashSet();
            foreach (var name in names) if (have.Add(name)) { list.Add(name); count++; }
        }
        return count;
    }

    /// A rule of the user that names this site and does not send it to the main server (directly, blocked, another server). A rule bound to a program or a port as well speaks only of those, so it does not count.
    static bool SaysOtherwise(JsonNode? node, string name, Dictionary<string, List<JsonNode?>> inline)
    {
        if (node is not JsonObject rule || SlotConfig.RoutesTo(rule, SlotConfig.ProxyTag) || SlotConfig.Action(rule) is not ("route" or "reject")) return false;
        return Plain(rule) && (Names(rule, name) || Items(rule["rule_set"]).Any(t => inline.TryGetValue(t, out var set) && set.OfType<JsonObject>().Any(r => Plain(r) && Names(r, name))));
    }
    static bool Plain(JsonObject rule) => !rule.Any(kv => kv.Key.StartsWith("process_", StringComparison.Ordinal) || kv.Key is "port" or "port_range" or "network" or "protocol" or "inbound" or "invert" or "type");
    static bool Names(JsonObject rule, string name) => Items(rule["domain"]).Contains(name) || Items(rule["domain_suffix"]).Any(s => name == s.TrimStart('.') || name.EndsWith("." + s.TrimStart('.'), StringComparison.Ordinal));
    static IEnumerable<string> Items(JsonNode? n) => n switch { JsonArray a => a.Select(SlotConfig.Str).OfType<string>(), _ => SlotConfig.Str(n) is { } one ? new[] { one } : Array.Empty<string>() };
}
