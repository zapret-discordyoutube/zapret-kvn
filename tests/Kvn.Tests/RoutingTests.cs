using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Routing;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The routing helpers against what the Python helpers make of the same inputs (tools/golden_routing.py): list values, the "simple rule" builder, TUN bypass lists, the three-way merge of the
/// shipped template, the repair of a pasted config. The inputs are field forms people really type (v2rayN lines, Cyrillic domains, folders of games), the template is the shipped one.
public class RoutingTests
{
    static JsonObject Golden => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "routing.golden.json")))!.AsObject();
    static List<string> Strs(JsonNode? n) => (n as JsonArray ?? new JsonArray()).Select(x => x!.ToString()).ToList();
    static string Short(string s) => s.Length > 40 ? s[..40] : s;

    [Fact]
    public void Domains_and_list_fields_are_reduced_to_what_the_core_sees_exactly_as_in_python()
    {
        var problems = new List<string>(); var g = Golden;
        foreach (var d in g["domains"]!.AsArray())
        {
            var input = d!["in"]!.ToString();
            if (ListValues.NormalizeDomain(input) != d["plain"]!.ToString()) problems.Add($"domain '{Short(input)}': {d["plain"]} vs {ListValues.NormalizeDomain(input)}");
            if (ListValues.NormalizeDomain(input, true) != d["dot"]!.ToString()) problems.Add($"domain '{Short(input)}' (leading dot)");
            if (SimpleRule.NormalizeDomain(input) != d["simple"]!.ToString()) problems.Add($"simple domain '{Short(input)}'");
        }
        foreach (var l in g["lists"]!.AsArray())
        {
            var field = l!["field"]!.ToString(); var text = l["in"]!.ToString(); var (values, probs) = ListValues.ParseList(field, text); var tag = $"{field} '{Short(text)}'";
            if (!values.SequenceEqual(Strs(l["values"]))) problems.Add($"{tag}: values"); if (!probs.SequenceEqual(Strs(l["problems"]))) problems.Add($"{tag}: problems"); if (!ListValues.SplitValues(field, text).SequenceEqual(Strs(l["split"]))) problems.Add($"{tag}: split");
        }
        foreach (var v in g["value_problems"]!.AsArray())
        {
            var vals = v!["values"]!.AsArray().Select(x => x is JsonValue jv && jv.TryGetValue<string>(out var s) ? (object?)s : 5).ToList();
            if (!ListValues.ValueProblems(v["field"]!.ToString(), vals).SequenceEqual(Strs(v["result"]))) problems.Add($"value_problems {v["field"]}");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences:\n" + string.Join("\n", problems.Take(25)));
    }

    [Fact]
    public void The_simple_rule_builder_makes_the_same_native_rule_summary_and_errors_as_in_python()
    {
        var problems = new List<string>(); var g = Golden; int n = 0;
        foreach (var r in g["rules"]!.AsArray())
        {
            n++; var sets = new HashSet<string>(Strs(r!["rule_sets"])); var built = SimpleRule.Build(r["target"]!.ToString(), r["sites"]!.ToString(), r["ips"]!.ToString(), r["programs"]!.ToString(), sets, r["except_russian"]!.GetValue<bool>());
            var tag = $"#{n} [{r["target"]}] '{Short(r["sites"]!.ToString())}' '{Short(r["ips"]!.ToString())}' '{Short(r["programs"]!.ToString())}'"; var errors = Strs(r["errors"]);
            if (!built.Errors.SequenceEqual(errors)) { problems.Add($"{tag}: errors [{string.Join(" | ", errors)}] vs [{string.Join(" | ", built.Errors)}]"); continue; }
            if ((r["rule"] is null) != (built.Rule is null)) { problems.Add($"{tag}: rule presence"); continue; }
            if (r["rule"] is not null) { var diff = JsonDiff.Paths(r["rule"], built.Rule); if (diff.Count > 0) problems.Add($"{tag}: rule differs at {string.Join(", ", diff.Take(3))}"); if (built.Summary != r["summary"]!.ToString()) problems.Add($"{tag}: summary '{r["summary"]}' vs '{built.Summary}'"); }
        }
        foreach (var p in g["patterns"]!.AsArray())
        {
            var input = p!["in"]!.ToString(); if (input.Trim().Length == 0) continue; var pattern = SimpleRule.ProcessPattern(input);
            if (pattern != p["pattern"]!.ToString()) problems.Add($"pattern '{input}': {p["pattern"]} vs {pattern}"); if (SimpleRule.ProcessDisplay(pattern) != p["display"]?.ToString()) problems.Add($"display '{input}'"); if (SimpleRule.IsFolderEntry(input) != p["folder"]!.GetValue<bool>()) problems.Add($"folder '{input}'");
        }
        foreach (var i in g["insert"]!.AsArray()) { var rules = new JsonArray(i!["rules"]!.AsArray().Select(x => x?.DeepClone()).ToArray()); if (SimpleRule.InsertIndex(rules) != i["index"]!.GetValue<int>()) problems.Add("insert_index " + rules.ToJsonString()); }
        Assert.True(n > 500, "corpus missing"); Assert.True(problems.Count == 0, $"{problems.Count} of {n} rules differ:\n" + string.Join("\n", problems.Take(25)));
    }

    [Fact]
    public void TUN_bypass_lists_are_parsed_collapsed_widened_and_written_into_the_document_as_in_python()
    {
        var problems = new List<string>(); var g = Golden;
        foreach (var t in g["tun"]!.AsArray())
        {
            var input = t!["in"]!.ToString(); var parsed = TunBypass.ParseAddresses(input); var tag = $"'{Short(input)}'";
            if (!parsed.Cidrs.SequenceEqual(Strs(t["cidrs"]))) problems.Add($"{tag}: cidrs [{string.Join(",", Strs(t["cidrs"]))}] vs [{string.Join(",", parsed.Cidrs)}]"); if (!parsed.Errors.SequenceEqual(Strs(t["errors"]))) problems.Add($"{tag}: errors [{string.Join(" | ", Strs(t["errors"]))}] vs [{string.Join(" | ", parsed.Errors)}]");
            if (!TunBypass.WidenToSubnet(parsed.Cidrs).SequenceEqual(Strs(t["widened"]))) problems.Add($"{tag}: widened"); if (TunBypass.Summary(parsed.Cidrs) != t["summary"]!.ToString()) problems.Add($"{tag}: summary");
        }
        foreach (var c in g["collapse"]!.AsArray()) if (!TunBypass.Collapse(Strs(c!["in"])).SequenceEqual(Strs(c["out"]))) problems.Add($"collapse [{string.Join(",", Strs(c["in"]))}]: [{string.Join(",", Strs(c["out"]))}] vs [{string.Join(",", TunBypass.Collapse(Strs(c["in"])))}]");
        foreach (var d in g["tun_doc"]!.AsArray())
        {
            var doc = new JsonObject { ["inbounds"] = new JsonArray(new JsonObject { ["type"] = "mixed", ["tag"] = "mixed-in" }, new JsonObject { ["type"] = "tun", ["tag"] = "tun-in", ["interface_name"] = "x", [TunBypass.Field] = new JsonArray("198.51.100.0/24") }), ["route"] = new JsonObject { ["rules"] = new JsonArray() } };
            var add = Strs(d!["add"]); var added = TunBypass.AddToDocument(doc, add); var removed = add.Count > 0 ? TunBypass.RemoveFromDocument(doc, new[] { "198.51.100.0/24" }) : TunBypass.RemoveFromDocument(doc);
            if (!added.SequenceEqual(Strs(d["added"]))) problems.Add($"tun_doc {string.Join(",", add)}: added"); if (!removed.SequenceEqual(Strs(d["removed"]))) problems.Add($"tun_doc {string.Join(",", add)}: removed"); var diff = JsonDiff.Paths(d["doc"], doc); if (diff.Count > 0) problems.Add($"tun_doc {string.Join(",", add)}: document differs at {string.Join(", ", diff.Take(3))}");
            if (!TunBypass.Current(doc).SequenceEqual(Strs(d["current"]))) problems.Add($"tun_doc {string.Join(",", add)}: current");
        }
        Assert.Throws<KeyNotFoundException>(() => TunBypass.AddToDocument(new JsonObject { ["inbounds"] = new JsonArray(new JsonObject { ["type"] = "mixed" }) }, new[] { "1.1.1.0/24" })); Assert.Equal("LookupError", g["tun_nodoc"]!["error"]!.ToString());
        var conns = g["remote"]!["connections"]!.AsArray().Select(c => new TunBypass.Connection(c![0]!.ToString(), c[1]!.ToString())).ToList();
        if (!TunBypass.RemoteAddressesOfPrograms(conns, Strs(g["remote"]!["entries"])).SequenceEqual(Strs(g["remote"]!["result"]))) problems.Add("remote addresses of programs");
        Assert.True(problems.Count == 0, $"{problems.Count} differences:\n" + string.Join("\n", problems.Take(25)));
    }

    [Fact]
    public void The_three_way_template_merge_and_the_repair_of_a_pasted_config_match_python()
    {
        var problems = new List<string>(); var g = Golden;
        foreach (var m in g["merge"]!.AsArray())
        {
            var name = m!["name"]!.ToString(); var active = (JsonObject)m["active"]!.DeepClone(); var previous = (JsonObject)m["previous"]!.DeepClone(); var current = (JsonObject)m["current"]!.DeepClone();
            var merged = TemplateSync.MergeStockSections(active, previous, current); var diff = JsonDiff.Paths(m["merged"], merged); if (diff.Count > 0) problems.Add($"merge '{name}': differs at {string.Join(", ", diff.Take(3))}");
            if (!merged.Select(kv => kv.Key).SequenceEqual(((JsonObject)m["merged"]!).Select(kv => kv.Key))) problems.Add($"merge '{name}': section order");
            if (TemplateSync.HasDanglingDnsRuleSets(active) != m["dangling_active"]!.GetValue<bool>() || TemplateSync.HasDanglingDnsRuleSets(current) != m["dangling_current"]!.GetValue<bool>()) problems.Add($"merge '{name}': dangling");
            var dropped = TemplateSync.DropDanglingDnsRules(current); var dd = JsonDiff.Paths(m["dropped"], dropped); if (dd.Count > 0) problems.Add($"merge '{name}': dropped differs at {string.Join(", ", dd.Take(2))}");
        }
        foreach (var r in g["repair"]!.AsArray())
        {
            var input = r!["in"]!.ToString(); var repaired = ConfigCheck.TryRepairText(input);
            if ((r["text"] is null) != (repaired is null)) { problems.Add($"repair '{Short(input)}': presence"); continue; }
            if (repaired is not null) { if (repaired.RepairedText != r["text"]!.ToString()) problems.Add($"repair '{Short(input)}': text"); if (repaired.Description != r["description"]!.ToString()) problems.Add($"repair '{Short(input)}': description"); }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences:\n" + string.Join("\n", problems.Take(25)));
    }

    [Fact]
    public void The_site_checker_and_the_rule_captions_match_python_on_the_shipped_template()
    {
        var problems = new List<string>(); var g = Golden;
        // the rule sets are matched by a fixed rule and the names resolve from a fixed table: the same in the Python run
        bool? Match(JsonObject definition, string value)
        {
            var tag = definition["tag"]?.ToString() ?? "";
            if (tag.Contains("ru") && !tag.StartsWith("geoip")) return value.EndsWith(".ru") || value.EndsWith(".su") || value.EndsWith(".xn--p1ai");
            if (tag.StartsWith("geoip")) return tag.EndsWith("ru") ? value.StartsWith("77.") : (definition["type"]?.ToString() == "remote" ? null : false);
            if (definition["type"]?.ToString() == "remote") return null;
            return value.EndsWith(".com") && tag.StartsWith("geosite");
        }
        var table = g["table"]!.AsObject().ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)Strs(kv.Value)); IReadOnlyList<string> Resolve(string name) => table.TryGetValue(name, out var ips) ? ips : Array.Empty<string>();
        foreach (var e in g["explain"]!.AsArray())
        {
            var doc = (JsonObject)g["explain_docs"]![e!["doc"]!.ToString()]!; var host = e["host"]!.ToString(); bool tun = e["tun"]!.GetValue<bool>(); var tag = $"{e["doc"]} tun={tun} {host}";
            var v = RouteExplain.Explain(doc, host, tun, Match, Resolve);
            if (v.Target != e["target"]!.ToString()) problems.Add($"{tag}: target {e["target"]} vs {v.Target}"); if (v.RuleIndex != e["rule_index"]?.GetValue<int>()) problems.Add($"{tag}: rule {e["rule_index"]} vs {v.RuleIndex}");
            if (!v.Maybe.Select(m => $"{m.Index}:{m.Reason}").SequenceEqual(e["maybe"]!.AsArray().Select(m => $"{m![0]}:{m[1]}"))) problems.Add($"{tag}: maybe"); if (!v.Ips.SequenceEqual(Strs(e["ips"]))) problems.Add($"{tag}: ips"); if (!v.Notes.SequenceEqual(Strs(e["notes"]))) problems.Add($"{tag}: notes"); if (v.Host != e["resolved_host"]!.ToString()) problems.Add($"{tag}: host {e["resolved_host"]} vs {v.Host}");
        }
        foreach (var r in g["summaries"]!.AsArray())
        {
            var rule = r!["rule"]!; var tag = "summary " + Short(rule.ToJsonString());
            if (Catalog.MatchSummary(rule) != r["match"]!.ToString()) problems.Add($"{tag}: match '{r["match"]}' vs '{Catalog.MatchSummary(rule)}'"); if (Catalog.ActionSummary(rule) != r["action"]!.ToString()) problems.Add($"{tag}: action"); if (Catalog.ActionSummary(rule, true) != r["dns_action"]!.ToString()) problems.Add($"{tag}: dns action");
        }
        foreach (var l in g["labels"]!.AsArray())
        {
            var label = l!["label"]!.ToString(); string actual = l["field"] is { } f ? Catalog.FieldLabel(f.ToString()) : l["enum"] is JsonArray en ? Catalog.EnumLabel(en[0]!.ToString(), en[1]!.ToString()) : Catalog.OutboundLabel(l["outbound"]!.ToString());
            if (actual != label) problems.Add($"label {l.ToJsonString()}: {actual}");
        }
        Assert.True(g["explain"]!.AsArray().Count >= 50, "corpus missing"); Assert.True(problems.Count == 0, $"{problems.Count} differences:\n" + string.Join("\n", problems.Take(25)));
    }
}

/// The checker with the REAL sing-box and the shipped rule sets (geosite-category-ru, geoip-ru...): the core itself says what a rule set contains.
public class RouteCheckRealTests
{
    [RealCoreFact]
    public void The_shipped_template_sends_a_Russian_site_directly_and_a_foreign_one_through_the_VPN_by_the_cores_own_rule_sets()
    {
        var dir = RealCoreFactAttribute.CoreDir; var exe = Path.Combine(dir, "sing-box.exe"); if (!Directory.Exists(Path.Combine(dir, "rule-set"))) return;
        var doc = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; using var matcher = new RuleSetMatcher(exe, Path.Combine(Path.GetTempPath(), "kvn-rc-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.True(matcher.Match((JsonObject)RouteDocument.SectionItems(doc, "route", "rule_set").First(x => x!["tag"]!.ToString() == "geosite-category-ru")!, "yandex.ru"), "the core must know yandex.ru in geosite-category-ru");
        var ru = RouteExplain.Explain(doc, "yandex.ru", tun: false, matcher.Match); var foreign = RouteExplain.Explain(doc, "example.com", tun: false, matcher.Match);
        Assert.Equal("direct", ru.Target); Assert.NotNull(ru.RuleIndex); Assert.Equal(RouteDocument.ProxyTag, foreign.Target);   // the rest goes to `final`: the proxy
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"route check: yandex.ru -> {ru.Target} (rule {ru.RuleIndex}), example.com -> {foreign.Target}{Environment.NewLine}");
    }
}

/// The user's active config, edited through the service and judged by the real core: whatever the forms write, `sing-box check` must accept it.
[Collection("RealCores")]
public class RoutingConfigTests
{
    static (RoutingConfig Cfg, AppPaths Paths) Make()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-rt-" + Guid.NewGuid().ToString("N")[..8]); var app = Path.Combine(d, "app"); Directory.CreateDirectory(Path.Combine(app, "templates", "sing-box"));
        File.WriteAllText(Path.Combine(app, "templates", "sing-box", "default.json"), RealData.Text("template.json"));
        var paths = new AppPaths(app, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; return (new RoutingConfig(paths), paths);
    }

    [RealCoreFact]
    public async Task A_simple_rule_a_bypass_list_and_a_reset_leave_a_config_the_real_core_accepts()
    {
        var (cfg, paths) = Make(); int changes = 0; cfg.Changed += () => changes++; var exe = Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe");
        var before = cfg.Load().Document!; int rulesBefore = RoutingConfig.Rules(before).Count;
        Assert.Equal("success", (await ConfigCheck.CheckTextAsync(exe, File.ReadAllText(paths.TemplateFile), paths.RuntimeDirectory)).Level);   // the stock template itself is accepted
        // A rule through the proxy for a site, an address and a program, except Russian sites: an ordinary logical rule, placed after the service rules.
        var parsed = cfg.AddSimple("proxy", "youtube.com, *.ytimg.com\ngeosite:nope-does-not-exist".Replace("\ngeosite:nope-does-not-exist", ""), "8.8.8.0/24", "telegram.exe", exceptRussian: true);
        var after = cfg.Load().Document!; var rules = RoutingConfig.Rules(after); Assert.Equal(rulesBefore + 1, rules.Count); int at = SimpleRule.InsertIndex(new JsonArray(RoutingConfig.Rules(before).Select(r => (JsonNode?)r.DeepClone()).ToArray()));
        Assert.Equal("logical", rules[at]["type"]!.ToString()); Assert.Equal("and", rules[at]["mode"]!.ToString()); Assert.Equal("proxy", rules[at]["outbound"]!.ToString()); Assert.Contains("youtube.com", parsed.Summary);
        Assert.Equal("success", (await ConfigCheck.CheckTextAsync(exe, File.ReadAllText(paths.TemplateFile), paths.RuntimeDirectory)).Level);
        // The site checker, with the real rule sets, sees the new rule fire for youtube.com.
        using (var matcher = new RuleSetMatcher(exe, paths.RuntimeDirectory)) { var v = RouteExplain.Explain(after, "youtube.com", tun: false, matcher.Match); Assert.Equal(at, v.RuleIndex); Assert.Equal("proxy", v.Target); }
        // A rule with an error is refused and the file stays as it was.
        var text = File.ReadAllText(paths.TemplateFile); Assert.Throws<ArgumentException>(() => cfg.AddSimple("proxy", "not a site!!", "", "", false)); Assert.Equal(text, File.ReadAllText(paths.TemplateFile));
        // The bypass list is the TUN inbound's own field; wrong lines are refused as a whole.
        Assert.NotEmpty(cfg.SetBypass("203.0.113.0/24, 8.8.8.8\n10.0.0.1")); Assert.Empty(cfg.Bypass()); Assert.Empty(cfg.SetBypass("24.105.0.0/18, 93.184.216.34\n# the game server"));
        Assert.Equal(new[] { "24.105.0.0/18", "93.184.216.34/32" }, cfg.Bypass()); Assert.Equal("success", (await ConfigCheck.CheckTextAsync(exe, File.ReadAllText(paths.TemplateFile), paths.RuntimeDirectory)).Level);
        // Moving and removing rules; a text that is not an object is refused; the reset brings the shipped file back.
        cfg.MoveRule(at, 1); Assert.Equal("logical", RoutingConfig.Rules(cfg.Load().Document!)[at + 1]["type"]!.ToString()); cfg.RemoveRule(at + 1); Assert.Equal(rulesBefore, RoutingConfig.Rules(cfg.Load().Document!).Count);
        Assert.Contains("JSON-объектом", cfg.SaveText("[1,2]")); Assert.Contains("Строка", cfg.SaveText("{ nope"));
        cfg.ResetToStock(); Assert.Equal(RealData.Text("template.json").TrimEnd(), File.ReadAllText(paths.TemplateFile).TrimEnd()); Assert.Equal(5, changes);   // add, bypass, move, remove, reset: refused edits write nothing
        // A broken text is reported by the core in words; a pasted string is repaired with a backup.
        var bad = await ConfigCheck.CheckTextAsync(exe, "{\"outbounds\":[{\"type\":\"direct\",\"tagg\":\"x\"}]}", paths.RuntimeDirectory); Assert.Equal("error", bad.Level); Assert.Contains("не знает поле", bad.Message);
        File.WriteAllText(paths.TemplateFile, System.Text.Json.JsonSerializer.Serialize(RealData.Text("template.json"))); var (doc, _, notice) = cfg.Load(); Assert.NotNull(doc); Assert.Contains("восстановлен автоматически", notice); Assert.True(File.Exists(paths.TemplateFile + ".invalid.bak"));
    }
}

public class TemplateUpdateTests
{
    [RealDataFact]
    public void A_new_shipped_template_updates_the_untouched_sections_and_keeps_every_section_the_user_edited()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-tu-" + Guid.NewGuid().ToString("N")[..8]); var app = Path.Combine(d, "app"); var shipped = Path.Combine(app, "templates", "sing-box", "default.json"); Directory.CreateDirectory(Path.GetDirectoryName(shipped)!);
        File.WriteAllText(shipped, RealData.Text("template.json")); var paths = new AppPaths(app, Path.Combine(d, "data"));
        var first = paths.SyncTemplates(); Assert.True(File.Exists(paths.TemplateFile)); Assert.True(File.Exists(Path.Combine(paths.DataDirectory, "templates-installed", "sing-box", "default.json"))); Assert.Empty(first.ConfigsPreserved);
        // the user edits `route` (a rule of their own)
        var cfg = new RoutingConfig(paths); cfg.AddSimple("direct", "mysite.example", "", "", false); var userRoute = JsonNode.Parse(File.ReadAllText(paths.TemplateFile))!["route"]!.ToJsonString();
        // the next release changes `dns.final` and the log level; the user's rules must survive, the untouched sections must follow
        var v2 = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; v2["log"] = new JsonObject { ["level"] = "error", ["timestamp"] = true }; File.WriteAllText(shipped, RouteDocument.Dump(v2));
        var second = paths.SyncTemplates(); var active = (JsonObject)JsonNode.Parse(File.ReadAllText(paths.TemplateFile))!;
        Assert.Equal("error", active["log"]!["level"]!.ToString()); Assert.Equal(userRoute, active["route"]!.ToJsonString()); Assert.Contains(second.ConfigsUpdated, k => k == "sing-box/default.json"); Assert.Contains(second.ConfigsPreserved, k => k == "sing-box/default.json");
        // running it again changes nothing
        var third = paths.SyncTemplates(); Assert.Empty(third.ConfigsUpdated); Assert.Empty(third.TemplatesUpdated);
    }
}
