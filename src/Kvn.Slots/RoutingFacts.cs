using System.Text.Json.Nodes;
namespace Kvn.Slots;

/// How the person's routing is set up, in counts and kinds only: no site, program or server name leaves the PC. Missing from the diagnostics of the Gemini complaint (2026-12-22): "through the VPN" and
/// "only the selected sites" look the same in a report without it, and so do a service on its own server and one that is off.
public static class RoutingFacts
{
    static readonly string[] ProgramKeys = { "process_name", "process_path", "process_path_regex" };
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// The kind of an outbound: the fixed tags of the app by name, everything else (a tag the person wrote may be a server's name) as "other".
    static string Kind(string? tag) => tag switch
    {
        null => "none", "proxy" or "direct" or "block" => tag,
        _ when tag.StartsWith("zapret-", StringComparison.Ordinal) => "service", _ => "other",
    };

    public static JsonObject Of(JsonObject config)
    {
        var route = config["route"] as JsonObject; var rules = (route?["rules"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        var byTarget = new SortedDictionary<string, int>(StringComparer.Ordinal); var programs = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var action = Str(rule["action"]) ?? "route"; var target = action == "route" ? Kind(Str(rule["outbound"])) : action;
            byTarget[target] = byTarget.GetValueOrDefault(target) + 1;
            if (ProgramKeys.Any(rule.ContainsKey)) programs[target] = programs.GetValueOrDefault(target) + 1;
        }
        return new JsonObject
        {
            ["final"] = Kind(Str(route?["final"])), ["rules"] = Counts(byTarget), ["program_rules"] = Counts(programs),
            ["services"] = new JsonObject(SlotConfig.Modes(config).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.ToString().ToLowerInvariant()))),
        };
    }

    static JsonObject Counts(SortedDictionary<string, int> counts) => new(counts.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
}
