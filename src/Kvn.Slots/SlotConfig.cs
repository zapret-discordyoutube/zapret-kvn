using System.Text.Json.Nodes;
namespace Kvn.Slots;

/// Writes the service slots into the active sing-box JSON (port of `slots/config_writer.py`; owner decision 2026-11-16). The user ticks a service and the app writes the slot selector, its route rules and its DNS into
/// the native JSON itself, so the raw config stays the routing source of truth and the blocks are visible on the routing pages. Unticking removes exactly what the app wrote: every block is recognised by its
/// `zapret-slot-` tag. At rest a slot selector has only the member `proxy` (it follows the main server), so the file is valid on its own; the runtime adds the server pool at launch.
public static class SlotConfig
{
    public const string SelectorPrefix = "zapret-slot-", DnsPrefix = Kvn.Runtime.DnsRuleStrategy.ServicePrefix, ProxyTag = "proxy", DirectTag = "direct";
    /// A service on the main server or straight past the tunnel (2026-12-18): a selector `zapret-app-<id>` whose only member is `proxy` or `direct`, and the service's route rules pointing at it. The runtime leaves
    /// it as it is (it is not a slot), and the member says the mode, so the config alone shows what the page shows.
    public const string AppPrefix = "zapret-app-";
    public static string SelectorTag(string slotId) => SelectorPrefix + slotId;
    public static string AppTag(string id) => AppPrefix + id;
    public static string DnsTag(string slotId) => DnsPrefix + slotId;

    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static bool IsSlotSelectorTag(string? tag) => tag is not null && tag.StartsWith(SelectorPrefix, StringComparison.Ordinal) && !tag.StartsWith(DnsPrefix, StringComparison.Ordinal);
    static bool IsDnsTag(string? tag) => tag is not null && tag.StartsWith(DnsPrefix, StringComparison.Ordinal);

    /// Python truthiness of a JSON value (`if strategy:`).
    static bool Truthy(JsonNode? n) => n switch
    {
        null => false, JsonArray a => a.Count > 0, JsonObject o => o.Count > 0,
        JsonValue v when v.TryGetValue<bool>(out var b) => b, JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue v when v.TryGetValue<long>(out var l) => l != 0, JsonValue v when v.TryGetValue<double>(out var d) => d != 0, _ => true,
    };

    /// Slots whose selector is in the config: the services on a server of their own.
    public static HashSet<string> EnabledSlots(JsonObject config, IReadOnlyList<SlotSpec>? catalog = null)
    {
        var known = (catalog ?? SlotCatalog.BuiltIn).Select(s => s.Id).ToHashSet(); var found = new HashSet<string>();
        if (config["outbounds"] is JsonArray outbounds)
            foreach (var o in outbounds)
            {
                var tag = o is JsonObject jo ? Str(jo["tag"]) : null;
                if (IsSlotSelectorTag(tag)) { var id = tag![SelectorPrefix.Length..]; if (known.Contains(id)) found.Add(id); }
            }
        return found;
    }

    /// What every built-in service does in this config: a slot selector = its own server, an app selector with `proxy` = the main server, with `direct` = past the tunnel; a service with neither is not listed (off).
    public static Dictionary<string, ServiceMode> Modes(JsonObject config, IReadOnlyList<SlotSpec>? catalog = null)
    {
        var modes = EnabledSlots(config, catalog).ToDictionary(id => id, _ => ServiceMode.Own); var known = (catalog ?? SlotCatalog.BuiltIn).Select(s => s.Id).ToHashSet();
        if (config["outbounds"] is JsonArray outbounds)
            foreach (var o in outbounds.OfType<JsonObject>())
            {
                var tag = Str(o["tag"]); if (tag is null || !tag.StartsWith(AppPrefix, StringComparison.Ordinal)) continue;
                var id = tag[AppPrefix.Length..]; if (!known.Contains(id) || modes.ContainsKey(id)) continue;
                var members = (o["outbounds"] as JsonArray)?.Select(Str).ToList() ?? new();
                modes[id] = members.Count == 1 && members[0] == DirectTag ? ServiceMode.Direct : ServiceMode.Main;
            }
        return modes;
    }

    /// True when the config still has the single AI service of 0.9.0-0.9.49.
    public static bool HasLegacyAi(JsonObject config) => config["outbounds"] is JsonArray outbounds && outbounds.OfType<JsonObject>().Any(o => Str(o["tag"]) == SelectorTag(SlotCatalog.LegacyAi));

    /// The single AI service of older versions becomes the four AI services, each on a server of its own (owner 2026-12-18: «разные сервера для разных ИИ»; the old setting goes to all four). The old blocks are
    /// removed by the writer itself (any `zapret-slot-` block of a service that is not wanted goes). A config without it comes back unchanged.
    public static JsonObject MigrateLegacy(JsonObject config)
    {
        if (!HasLegacyAi(config)) return config;
        var modes = Modes(config); foreach (var id in SlotCatalog.AiSplit) modes.TryAdd(id, ServiceMode.Own);
        return Apply(config, modes);
    }

    /// The config with exactly the `enabled` slots of `catalog` (the built-in one by default) written, each on a server of its own; the input is not changed.
    public static JsonObject Apply(JsonObject config, IEnumerable<string> enabled, IReadOnlyList<SlotSpec>? catalog = null) => ApplySlots(config, enabled, catalog ?? SlotCatalog.BuiltIn, keepApps: false);

    /// The config with every built-in service in `modes` written as it says (a service not listed, or `Off`, is removed); the input is not changed. Idempotent: a block that is already written keeps its place (the user
    /// may have moved or edited it in the editor); a service that changed between the main server and past the tunnel only changes its selector's member.
    public static JsonObject Apply(JsonObject config, IReadOnlyDictionary<string, ServiceMode> modes, IReadOnlyList<SlotSpec>? catalog = null)
    {
        var specs = catalog ?? SlotCatalog.BuiltIn;
        var result = ApplySlots(config, modes.Where(kv => kv.Value == ServiceMode.Own).Select(kv => kv.Key), specs, keepApps: true);
        var apps = specs.Where(s => modes.TryGetValue(s.Id, out var m) && m is ServiceMode.Main or ServiceMode.Direct).ToList();
        RemoveUnwantedApps(result, apps.Select(s => s.Id).ToHashSet());
        if (apps.Count == 0) return result;
        var outbounds = Array(result, "outbounds");
        if (apps.Any(s => modes[s.Id] == ServiceMode.Direct) && !outbounds.OfType<JsonObject>().Any(o => Str(o["tag"]) == DirectTag)) outbounds.Add(new JsonObject { ["type"] = "direct", ["tag"] = DirectTag });
        foreach (var spec in apps)
        {
            var member = modes[spec.Id] == ServiceMode.Direct ? DirectTag : ProxyTag; var tag = AppTag(spec.Id);
            if (outbounds.OfType<JsonObject>().FirstOrDefault(o => Str(o["tag"]) == tag) is { } existing) { existing["outbounds"] = Strings(new[] { member }); existing["default"] = member; }
            else outbounds.Add(new JsonObject { ["type"] = "selector", ["tag"] = tag, ["outbounds"] = Strings(new[] { member }), ["default"] = member, ["interrupt_exist_connections"] = true });
        }
        var rules = Array(Obj(result, "route"), "rules");
        var missing = apps.Where(s => !rules.Any(r => RoutesTo(r, AppTag(s.Id)))).ToList();
        if (missing.Count > 0) { int at = RouteInsertIndex(rules); foreach (var (rule, i) in RouteRules(missing, AppTag).Select((r, i) => (r, i))) rules.Insert(at + i, rule); }
        return result;
    }

    static void RemoveUnwantedApps(JsonObject config, HashSet<string> wantedIds)
    {
        var keep = wantedIds.Select(AppTag).ToHashSet();
        bool Unwanted(string? tag) => tag is not null && tag.StartsWith(AppPrefix, StringComparison.Ordinal) && !keep.Contains(tag);
        if (config["outbounds"] is JsonArray outbounds) for (int i = outbounds.Count - 1; i >= 0; i--) if (outbounds[i] is JsonObject o && Unwanted(Str(o["tag"]))) outbounds.RemoveAt(i);
        if (config["route"] is JsonObject route && route["rules"] is JsonArray rules) for (int i = rules.Count - 1; i >= 0; i--) if (rules[i] is JsonObject r && Unwanted(Str(r["outbound"]))) rules.RemoveAt(i);
    }

    static JsonObject ApplySlots(JsonObject config, IEnumerable<string> enabled, IReadOnlyList<SlotSpec> catalog, bool keepApps)
    {
        var want = enabled.ToHashSet(); var wanted = catalog.Where(s => want.Contains(s.Id)).ToList();
        var result = (JsonObject)config.DeepClone();
        RemoveUnwanted(result, wanted.Select(s => s.Id).ToHashSet());
        if (!keepApps) RemoveUnwantedApps(result, new HashSet<string>());
        if (wanted.Count == 0) return result;
        var outbounds = Array(result, "outbounds"); var present = outbounds.OfType<JsonObject>().Select(o => Str(o["tag"])).ToHashSet();
        foreach (var spec in wanted) if (!present.Contains(SelectorTag(spec.Id))) outbounds.Add(Selector(spec));
        var route = Obj(result, "route"); var rules = Array(route, "rules");
        var missing = wanted.Where(s => !rules.Any(r => RoutesTo(r, SelectorTag(s.Id)))).ToList();
        if (missing.Count > 0) { int at = RouteInsertIndex(rules); foreach (var (rule, i) in RouteRules(missing, SelectorTag).Select((r, i) => (r, i))) rules.Insert(at + i, rule); }
        WriteDns(result, wanted);
        return result;
    }

    static JsonArray Array(JsonObject parent, string key)
    {
        if (parent[key] is JsonArray a) return a;
        var created = new JsonArray(); parent[key] = created; return created;   // missing (or not a list, which the editor refuses to save anyway): a list is made
    }

    static JsonObject Obj(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject o) return o;
        var created = new JsonObject(); parent[key] = created; return created;
    }

    internal static JsonArray Strings(IEnumerable<string> items) => new(items.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());

    static JsonObject Selector(SlotSpec spec) => new()
    {
        ["type"] = "selector", ["tag"] = SelectorTag(spec.Id), ["outbounds"] = Strings(new[] { ProxyTag }), ["default"] = ProxyTag,
        ["interrupt_exist_connections"] = true,   // switching this slot's server cuts only this service's connections
    };

    /// sing-box ANDs different match fields inside one rule, so apps, names and ranges are separate rules, in the router's order (apps, then names, then ranges), as on Android.
    static List<JsonObject> RouteRules(List<SlotSpec> specs, Func<string, string> target)
    {
        var rules = new List<JsonObject>();
        foreach (var (field, pick) in new (string, Func<SlotSpec, IReadOnlyList<string>>)[] { ("process_name", s => s.ProcessNames), ("domain_suffix", s => s.DomainSuffixes), ("ip_cidr", s => s.IpCidrs) })
            foreach (var spec in specs) { var items = pick(spec); if (items.Count > 0) rules.Add(new JsonObject { [field] = Strings(items), ["action"] = "route", ["outbound"] = target(spec.Id) }); }
        return rules;
    }

    /// Before the first rule that sends traffic to the main server: the leading sniff, DNS hijack, rejects and the user's direct rules stay first; the always-proxy names, the blocked-sites rule set and the RU-direct
    /// rules come after, so a Russian address cannot take a slot's traffic out of the tunnel.
    internal static int RouteInsertIndex(JsonArray rules)
    {
        for (int i = 0; i < rules.Count; i++) if (RoutesTo(rules[i], ProxyTag)) return i;
        for (int i = 0; i < rules.Count; i++) if (rules[i] is JsonObject r && Action(r) == "route" && Str(r["outbound"]) == "direct" && r.ContainsKey("rule_set")) return i;
        return rules.Count;
    }

    internal static string? Action(JsonObject rule) => rule.ContainsKey("action") ? Str(rule["action"]) : "route";
    internal static bool RoutesTo(JsonNode? rule, string outbound) => rule is JsonObject r && Action(r) == "route" && Str(r["outbound"]) == outbound;

    /// The node DNS of the main server: plain servers with `detour: proxy`, and the fallback that races them.
    static (List<JsonObject> Plain, JsonObject? Race) NodeDns(JsonObject dns)
    {
        var servers = (dns["servers"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        var plain = servers.Where(s => Str(s["detour"]) == ProxyTag && Str(s["type"]) is "udp" or "tcp").ToList();
        var plainTags = plain.Select(s => Str(s["tag"])).ToHashSet();
        var race = plainTags.Count > 0 ? servers.FirstOrDefault(s => Str(s["type"]) == "fallback" && ((s["servers"] as JsonArray)?.Select(x => Str(x)) ?? Enumerable.Empty<string?>()).All(plainTags.Contains)) : null;
        return (plain, race);
    }

    /// The DNS that goes through the main server (the race of its plain servers, or the only one); null = the profile has a DNS of its own.
    internal static string? NodeDnsTag(JsonObject dns) { var (plain, race) = NodeDns(dns); return plain.Count == 0 ? null : Str((race ?? plain[0])["tag"]); }
    /// Where a DNS rule for names of the tunnel goes: before the first rule that already asks the main server, otherwise after the rest.
    internal static int NodeDnsIndex(JsonObject dns, JsonArray rules)
    {
        var (plain, race) = NodeDns(dns); var tags = plain.Select(s => Str(s["tag"])).ToHashSet(); if (race is not null) tags.Add(Str(race["tag"]));
        for (int i = 0; i < rules.Count; i++) if (rules[i] is JsonObject r && tags.Contains(Str(r["server"]))) return i;
        return rules.Count;
    }

    /// A slot's names are resolved through the slot's own server (Android 0.6.2 lesson: a googlevideo address chosen by the main node can be unreachable from the slot's node). Only when the profile's DNS goes
    /// through the node; a profile with its own DNS is left alone.
    static void WriteDns(JsonObject config, List<SlotSpec> specs)
    {
        if (config["dns"] is not JsonObject dns) return;
        var (plain, race) = NodeDns(dns); if (plain.Count == 0) return;
        var servers = Array(dns, "servers"); var present = servers.OfType<JsonObject>().Select(s => Str(s["tag"])).ToHashSet(); var rules = Array(dns, "rules"); var missingRules = new List<JsonObject>();
        foreach (var spec in specs)
        {
            var slot = DnsTag(spec.Id); var members = new List<string>();
            foreach (var server in plain)
            {
                var copy = (JsonObject)server.DeepClone(); var tag = $"{slot}-{Str(server["type"])}"; copy["tag"] = tag; copy["detour"] = SelectorTag(spec.Id); members.Add(tag);
                if (!present.Contains(tag)) servers.Add(copy);
            }
            if (!present.Contains(slot))
                servers.Add(new JsonObject { ["type"] = "fallback", ["tag"] = slot, ["servers"] = Strings(members), ["strategy"] = race?["strategy"]?.DeepClone() ?? "parallel", ["timeout"] = race?["timeout"]?.DeepClone() ?? "6s" });
            if (!rules.Any(r => r is JsonObject jr && Str(jr["server"]) == slot)) missingRules.AddRange(DnsRules(spec));
        }
        if (missingRules.Count == 0) return;
        var nodeTags = plain.Select(s => Str(s["tag"])).ToHashSet(); if (race is not null) nodeTags.Add(Str(race["tag"]));
        int at = rules.Count; for (int i = 0; i < rules.Count; i++) if (rules[i] is JsonObject r && nodeTags.Contains(Str(r["server"]))) { at = i; break; }
        for (int i = 0; i < missingRules.Count; i++) rules.Insert(at + i, missingRules[i]);
    }

    static List<JsonObject> DnsRules(SlotSpec spec)
    {
        var rules = new List<JsonObject>();
        foreach (var (field, items) in new[] { ("process_name", spec.ProcessNames), ("domain_suffix", spec.DomainSuffixes) })
        {
            if (items.Count == 0) continue;
            var rule = new JsonObject { [field] = Strings(items), ["action"] = "route", ["server"] = DnsTag(spec.Id), ["disable_cache"] = true };   // the slot's server can change: a cached answer of the previous node would bring the mismatch back
            rules.Add(rule);
        }
        return rules;
    }

    static void RemoveUnwanted(JsonObject config, HashSet<string> wantedIds)
    {
        var keepSelectors = wantedIds.Select(SelectorTag).ToHashSet(); var keepDns = wantedIds.Select(DnsTag).ToHashSet();
        // zapret-slot-dns-youtube-udp -> zapret-slot-dns-youtube
        string DnsSlot(string tag) { foreach (var keep in keepDns) if (tag == keep || tag.StartsWith(keep + "-", StringComparison.Ordinal)) return keep; return tag; }
        void Filter(JsonArray list, Func<JsonObject, bool> remove) { for (int i = list.Count - 1; i >= 0; i--) if (list[i] is JsonObject o && remove(o)) list.RemoveAt(i); }
        if (config["outbounds"] is JsonArray outbounds) Filter(outbounds, o => IsSlotSelectorTag(Str(o["tag"])) && !keepSelectors.Contains(Str(o["tag"])!));
        if (config["route"] is JsonObject route && route["rules"] is JsonArray routeRules) Filter(routeRules, r => IsSlotSelectorTag(Str(r["outbound"])) && !keepSelectors.Contains(Str(r["outbound"])!));
        if (config["dns"] is JsonObject dns)
        {
            if (dns["servers"] is JsonArray servers) Filter(servers, s => IsDnsTag(Str(s["tag"])) && !keepDns.Contains(DnsSlot(Str(s["tag"])!)));
            if (dns["rules"] is JsonArray dnsRules) Filter(dnsRules, r => IsDnsTag(Str(r["server"])) && !keepDns.Contains(Str(r["server"])!));
        }
    }
}
