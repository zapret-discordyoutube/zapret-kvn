using System.Text;
using System.Text.Json.Nodes;
namespace Kvn.Routing;

public sealed record TemplateSyncResult(IReadOnlyList<string> TemplatesUpdated, IReadOnlyList<string> ConfigsUpdated, IReadOnlyList<string> ConfigsPreserved, IReadOnlyList<string> ConfigsRepaired, IReadOnlyList<(string Key, IReadOnlyList<string> Sections)> StaleSections)
{
    public bool Changed => TemplatesUpdated.Count > 0 || ConfigsUpdated.Count > 0 || ConfigsRepaired.Count > 0;
}

/// Templates and the user's active config (port of `application/template_sync.py`): the shipped sing-box template may change with a release, and the user's own edits must survive.
/// The self-updater preserves `data/`, so release builds carry the current templates. Before replacing a built-in template, its previous installed text is compared with the active
/// copy. An equivalent active copy is still stock and follows the new template byte for byte. Otherwise each top-level section (`dns`, `route`, `outbounds`…) that still equals the
/// previous template follows the new one, and every section the user edited is preserved.
public static class TemplateSync
{
    static bool SameJson(string left, string right)
    {
        try { return JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(left, Encoding.UTF8)), JsonNode.Parse(File.ReadAllText(right, Encoding.UTF8))); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { try { return File.ReadAllBytes(left).AsSpan().SequenceEqual(File.ReadAllBytes(right)); } catch (IOException) { return false; } }
    }
    static bool SameBytes(string left, string right) { try { return File.ReadAllBytes(left).AsSpan().SequenceEqual(File.ReadAllBytes(right)); } catch (IOException) { return false; } }

    static bool AtomicWrite(byte[] payload, string target)
    {
        if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(payload)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!); var tmp = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try { File.WriteAllBytes(tmp, payload); File.Move(tmp, target, true); } finally { try { File.Delete(tmp); } catch (IOException) { } }
        return true;
    }
    static JsonObject? LoadObject(string path) { try { return JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject; } catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; } }
    static byte[] Dump(JsonObject o) => new UTF8Encoding(false).GetBytes(RouteDocument.Dump(o));

    /// Three-way merge of top-level native sections. A section the user left equal to the previously shipped template follows the new template (added, replaced or removed with it). A section
    /// the user edited is kept verbatim. Keys only the user added are kept. Order follows the active document, new stock sections are appended in template order.
    public static JsonObject MergeStockSections(JsonObject active, JsonObject previous, JsonObject current)
    {
        var merged = new JsonObject();
        foreach (var (key, value) in active)
        {
            if (current.ContainsKey(key) || previous.ContainsKey(key))
                if (previous.ContainsKey(key) && JsonNode.DeepEquals(value, previous[key])) { if (current.ContainsKey(key)) merged[key] = current[key]?.DeepClone(); continue; }
            merged[key] = value?.DeepClone();
        }
        foreach (var (key, value) in current) if (!merged.ContainsKey(key) && !active.ContainsKey(key) && !previous.ContainsKey(key)) merged[key] = value?.DeepClone();
        // Sections are coupled: DNS rules point at rule sets declared in `route`. If the new stock DNS would name a rule set the user's route does not have (the user edited route, so it did not
        // follow the stock), the core would refuse to start. Keep the user's previous DNS section instead.
        if (merged.ContainsKey("dns") && !(active.ContainsKey("dns") && JsonNode.DeepEquals(merged["dns"], active["dns"])) && HasDanglingDnsRuleSets(merged)) { if (active.ContainsKey("dns")) merged["dns"] = active["dns"]?.DeepClone(); else merged.Remove("dns"); }
        return merged;
    }

    /// Rule-set tags a DNS/route rule refers to, including nested logical rules.
    static HashSet<string> RuleSetRefs(JsonNode? rule)
    {
        var refs = new HashSet<string>(); if (rule is not JsonObject o) return refs;
        if (o["rule_set"] is JsonValue v && v.TryGetValue<string>(out var s)) refs.Add(s); else if (o["rule_set"] is JsonArray a) foreach (var n in a) if (n is JsonValue nv && nv.TryGetValue<string>(out var t)) refs.Add(t);
        if (o["rules"] is JsonArray nested) foreach (var child in nested) refs.UnionWith(RuleSetRefs(child));
        return refs;
    }
    static HashSet<string> DeclaredRuleSets(JsonObject document) => document["route"] is JsonObject r && r["rule_set"] is JsonArray a ? a.OfType<JsonObject>().Select(i => i["tag"]).Where(t => t is JsonValue tv && tv.TryGetValue<string>(out _)).Select(t => t!.ToString()).ToHashSet() : new();
    static List<JsonNode?> DnsRules(JsonObject document) => document["dns"] is JsonObject d && d["rules"] is JsonArray r ? r.ToList() : new();

    /// True when a DNS rule names a rule set that `route.rule_set` does not declare. sing-box refuses such a config at start ("dns rule[N]: rule-set not found").
    public static bool HasDanglingDnsRuleSets(JsonObject document) { var declared = DeclaredRuleSets(document); return DnsRules(document).Any(r => RuleSetRefs(r).Except(declared).Any()); }

    /// A copy of the document without the DNS rules that name undeclared rule sets. The remaining rules and `dns.final` keep working.
    public static JsonObject DropDanglingDnsRules(JsonObject document)
    {
        var declared = DeclaredRuleSets(document); var copy = (JsonObject)document.DeepClone(); var dns = (JsonObject)copy["dns"]!;
        dns["rules"] = new JsonArray(DnsRules(document).Where(r => !RuleSetRefs(r).Except(declared).Any()).Select(r => r?.DeepClone()).ToArray()); return copy;
    }

    /// Undo the damage of an older merge that left stock DNS rules without their rule sets. Only a DNS section equal to the shipped one is touched (it is ours); a DNS the user wrote is never rewritten.
    static bool RepairDanglingDnsRules(string activeConfig, string bundledPath)
    {
        if (!File.Exists(activeConfig)) return false; var active = LoadObject(activeConfig); var current = LoadObject(bundledPath);
        if (active is null || current is null || !active.ContainsKey("dns")) return false;
        if (!JsonNode.DeepEquals(active["dns"], current["dns"]) || !HasDanglingDnsRuleSets(active)) return false;
        return AtomicWrite(Dump(DropDanglingDnsRules(active)), activeConfig);
    }

    /// Install native templates and let untouched sections follow them. `bundleDir/<engine>/**.json` are the shipped ones, `templatesDir` the installed copies, `configsDir` the user's active configs.
    public static TemplateSyncResult SyncPackagedTemplates(string bundleDir, string templatesDir, string configsDir, params string[] engines)
    {
        var templatesUpdated = new List<string>(); var configsUpdated = new List<string>(); var preserved = new List<string>(); var repaired = new List<string>(); var stale = new List<(string, IReadOnlyList<string>)>();
        foreach (var engine in engines.Length > 0 ? engines : new[] { "sing-box", "xray" })
        {
            var root = Path.Combine(bundleDir, engine); if (!Directory.Exists(root)) continue;
            foreach (var bundled in Directory.GetFiles(root, "*.json", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, bundled); var key = $"{engine}/{relative.Replace('\\', '/')}"; var installed = Path.Combine(templatesDir, engine, relative); var active = Path.Combine(configsDir, engine, relative);
                bool willChange = !SameBytes(installed, bundled);
                // Refresh the active copy first. If the start is interrupted between the two atomic writes, the active config is already on the safe new version and the template write is retried.
                if (willChange && File.Exists(installed) && File.Exists(active))
                {
                    if (SameJson(installed, active)) { if (AtomicWrite(File.ReadAllBytes(bundled), active)) configsUpdated.Add(key); }
                    else
                    {
                        var a = LoadObject(active); var previous = LoadObject(installed); var current = LoadObject(bundled);
                        if (a is not null && previous is not null && current is not null)
                        {
                            var merged = MergeStockSections(a, previous, current);
                            if (!JsonNode.DeepEquals(merged, a) && AtomicWrite(Dump(merged), active)) configsUpdated.Add(key);
                            if (!JsonNode.DeepEquals(merged, current)) preserved.Add(key);
                            var sections = current.Select(kv => kv.Key).Where(s => !JsonNode.DeepEquals(previous[s], current[s]) && !JsonNode.DeepEquals(merged[s], current[s])).ToList(); if (sections.Count > 0) stale.Add((key, sections));
                        }
                        else if (!SameJson(active, bundled)) preserved.Add(key);
                    }
                }
                if (RepairDanglingDnsRules(active, bundled)) repaired.Add(key);
                if (AtomicWrite(File.ReadAllBytes(bundled), installed)) templatesUpdated.Add(key);
            }
        }
        return new TemplateSyncResult(templatesUpdated, configsUpdated, preserved, repaired, stale);
    }
}
