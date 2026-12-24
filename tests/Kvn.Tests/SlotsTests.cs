using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Runtime;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_slots.py): the catalog, the writer on the REAL sing-box template and edited forms of it, the assignment of servers, the YouTube rescue and the runtime plan of the slots.
public class SlotsTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "slots.golden.json")))!;
    /// Python copied the general DNS strategy into every rule of a service; since 1.0.20 the rules follow the general word (`DnsRuleStrategy`).
    static JsonNode WithoutTheCopiedWord(JsonNode config)
    {
        var copy = config.DeepClone(); if (copy["dns"]?["rules"] is JsonArray rules) foreach (var r in rules.OfType<JsonObject>()) if (r["server"]?.ToString().StartsWith(SlotConfig.DnsPrefix) == true) r.Remove("strategy"); return copy;
    }
    static IEnumerable<JsonObject> Items(string key) => ((JsonArray)Golden[key]!).Cast<JsonObject>();
    static string[] Strings(JsonNode? n) => ((JsonArray)n!).Select(x => x!.ToString()).ToArray();
    static ProtocolCore CoreOf(string name) => name switch { "sing-box" => ProtocolCore.SingBox, "xray" => ProtocolCore.Xray, "hysteria" => ProtocolCore.Hysteria, "amnezia" => ProtocolCore.Amnezia, "naive" => ProtocolCore.Naive, _ => throw new ArgumentException(name) };
    static SlotNode NodeOf(JsonObject s) => new(s["id"]!.ToString(), s["server"]!.ToString(), CoreOf(s["core"]!.ToString()), s["alive"]?.GetValue<bool>(), s["speed"]?.GetValue<double>(), s["ping"]?.GetValue<int>(), s["order"]!.GetValue<int>());
    static Func<SlotNode, IReadOnlySet<string>> Keys(JsonObject map) => n => { var set = new HashSet<string>(SlotAssigner.DefaultHostKeys(n)); if (map[n.Id] is JsonArray extra) foreach (var k in extra) set.Add(k!.ToString()); return set; };
    static Dictionary<string, HashSet<string>> Failed(JsonObject f) => f.ToDictionary(kv => kv.Key, kv => Strings(kv.Value).ToHashSet());

    /// The diagnostics tell "only the selected sites" from "through the VPN" and a service on its own server from one that is off, and carry no name the person wrote (report of 2026-12-22).
    [Fact]
    public void The_routing_facts_of_the_real_template_tell_the_modes_apart_and_carry_no_names()
    {
        var template = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "template.json")))!;
        var facts = RoutingFacts.Of(template); Assert.Equal(template["route"]!["final"]!.ToString(), facts["final"]!.ToString()); Assert.Equal(((JsonArray)template["route"]!["rules"]!).Count, ((JsonObject)facts["rules"]!).Sum(kv => kv.Value!.GetValue<int>()));
        var own = RoutingFacts.Of(SlotConfig.Apply(template, new[] { "youtube" })); Assert.Equal("own", own["services"]!["youtube"]!.ToString());
        var selected = (JsonObject)template.DeepClone(); selected["route"]!["final"] = "direct"; Assert.Equal("direct", RoutingFacts.Of(selected)["final"]!.ToString());
        ((JsonArray)selected["route"]!["rules"]!).Add(new JsonObject { ["process_name"] = new JsonArray("chrome.exe"), ["outbound"] = "proxy" }); var program = RoutingFacts.Of(selected);
        Assert.True(((JsonObject)program["program_rules"]!)["proxy"]!.GetValue<int>() >= 1); Assert.DoesNotContain("chrome", program.ToJsonString());
    }

    [Fact]
    public void The_catalog_equals_Python()
    {
        var want = Items("catalog").ToList(); Assert.Equal(want.Count, SlotCatalog.Legacy.Count);   // the frozen corpus knows the catalog of 0.9.0-0.9.49
        for (int i = 0; i < want.Count; i++)
        {
            var s = SlotCatalog.Legacy[i]; Assert.Equal(want[i]["id"]!.ToString(), s.Id); Assert.Equal(want[i]["title"]!.ToString(), s.Title);
            Assert.Equal(Strings(want[i]["domains"]), s.DomainSuffixes); Assert.Equal(Strings(want[i]["processes"]), s.ProcessNames); Assert.Equal(Strings(want[i]["cidrs"]), s.IpCidrs);
        }
    }

    [Fact]
    public void The_writer_equals_Python_on_the_real_template_and_its_edited_forms_for_every_chain_of_ticks()
    {
        var variants = (JsonObject)Golden["variants"]!; var blobs = (JsonObject)Golden["blobs"]!; int steps = 0, changed = 0;
        foreach (var chain in Items("writer"))
        {
            var name = chain["variant"]!.ToString(); var current = (JsonObject)variants[name]!.DeepClone(); var fromBlob = chain["from_blob"]?.GetValue<bool>() ?? false;
            foreach (var step in ((JsonArray)chain["steps"]!).Cast<JsonObject>())
            {
                var input = fromBlob ? (JsonObject)variants[name]!.DeepClone() : current; var before = input.ToJsonString(); var enabled = Strings(step["enabled"]);
                var got = SlotConfig.Apply(input, enabled, SlotCatalog.Legacy);
                Assert.True(before == input.ToJsonString(), $"{name}: the input was changed");
                Assert.True(JsonNode.DeepEquals(WithoutTheCopiedWord(blobs[step["result"]!.ToString()]!), WithoutTheCopiedWord(got)), $"{name} {string.Join("+", enabled)}: the config differs from Python");
                Assert.Equal(Strings(step["enabled_after"]).Order(), SlotConfig.EnabledSlots(got, SlotCatalog.Legacy).Order());
                current = got; steps++; if (before != got.ToJsonString()) changed++;
            }
        }
        Assert.True(steps > 300 && changed > 200, $"{steps} steps, {changed} changed: the corpus must really exercise the writer");
    }

    [Fact]
    public void Assignment_equals_Python_for_pins_failures_dead_servers_and_sibling_entries_of_one_machine()
    {
        int following = 0, pinned = 0;
        foreach (var s in Items("assign"))
        {
            var pool = ((JsonArray)s["pool"]!).Cast<JsonObject>().Select(NodeOf).ToList();
            var pins = ((JsonObject)s["pins"]!).ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
            var got = SlotAssigner.Assign(Strings(s["slots"]), pool, s["main"]?.ToString(), pins, Failed((JsonObject)s["failed"]!), Keys((JsonObject)s["host_keys"]!));
            var want = ((JsonArray)s["result"]!).Cast<JsonObject>().ToList(); Assert.Equal(want.Count, got.Count);
            for (int i = 0; i < want.Count; i++)
            {
                Assert.Equal(want[i]["slot"]!.ToString(), got[i].SlotId); Assert.Equal(want[i]["node"]?.ToString(), got[i].Node?.Id); Assert.Equal(want[i]["pinned"]!.GetValue<bool>(), got[i].Pinned); Assert.Equal(want[i]["reason"]!.ToString(), got[i].Reason);
                if (got[i].Node is null) following++; if (got[i].Pinned) pinned++;
            }
        }
        Assert.True(following > 20 && pinned > 50, $"{following} slots on the main server, {pinned} pinned: the corpus must reach both");
    }

    [Fact]
    public void A_country_limits_only_the_automatic_choice_never_a_pin()
    {
        int limited = 0;
        foreach (var s in Items("assign"))
        {
            var pool = ((JsonArray)s["pool"]!).Cast<JsonObject>().Select(NodeOf).ToList(); var slots = Strings(s["slots"]); var pins = ((JsonObject)s["pins"]!).ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
            var free = SlotAssigner.Assign(slots, pool, s["main"]?.ToString(), pins, Failed((JsonObject)s["failed"]!), Keys((JsonObject)s["host_keys"]!));
            // «the country» of the first slot = every server but the one it got on «Авто»
            var first = free.FirstOrDefault(a => a.Node is not null && !a.Pinned); if (first is null) continue;
            var got = SlotAssigner.Assign(slots, pool, s["main"]?.ToString(), pins, Failed((JsonObject)s["failed"]!), Keys((JsonObject)s["host_keys"]!), (slot, n) => slot != first.SlotId || n.Id != first.Node!.Id);
            var mine = got.Single(a => a.SlotId == first.SlotId); Assert.NotEqual(first.Node!.Id, mine.Node?.Id); limited++;
            foreach (var a in got.Where(a => a.Pinned)) Assert.Equal(pins[a.SlotId], a.Node!.Id);   // pins stay as they are
        }
        Assert.True(limited > 20, $"{limited} scenarios limited");
    }

    [Fact]
    public void The_YouTube_rescue_equals_Python_including_the_cooldown_and_the_way_back_to_the_main_server()
    {
        int moves = 0, backs = 0;
        foreach (var s in Items("rescue"))
        {
            var pool = ((JsonArray)s["pool"]!).Cast<JsonObject>().Select(NodeOf).ToList(); var reachable = Strings(s["reachable"]).ToHashSet();
            var others = ((JsonObject)s["others"]!).ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
            var d = SlotRescue.YoutubeRescue(s["current"]?.ToString(), pool, s["main"]?.ToString(), others, Failed((JsonObject)s["failed"]!), n => reachable.Contains(n.Id), s["now"]!.GetValue<double>(), s["last"]?.GetValue<double>(), Keys((JsonObject)s["host_keys"]!));
            Assert.Equal(s["move"]!.GetValue<bool>(), d.Move); Assert.Equal(s["node"]?.ToString(), d.Node?.Id); Assert.Equal(s["reason"]!.ToString(), d.Reason);
            if (d.Move) moves++; if (d.Move && d.Node is null) backs++;
        }
        Assert.True(moves > 30 && backs >= 1, $"{moves} moves, {backs} ways back");
    }

    [Fact]
    public void The_runtime_plan_equals_Python_for_relays_helpers_provider_members_native_outs_and_direct_routes()
    {
        var members = new HashSet<string>(); int helpers = 0;
        foreach (var s in Items("plans"))
        {
            var config = (JsonObject)s["config"]!.DeepClone(); var assignments = new Dictionary<string, SlotServer?>();
            foreach (var kv in (JsonObject)s["assignments"]!)
            {
                if (kv.Value is not JsonObject rec) { assignments[kv.Key] = null; continue; }
                var plan = new PlanNode(rec["id"]!.ToString(), rec["name"]!.ToString(), rec["scheme"]!.ToString(), rec["server"]!.ToString(), rec["port"]!.GetValue<int>(), rec["link"]!.ToString(), (JsonObject)rec["outbound"]!.DeepClone());
                assignments[kv.Key] = new SlotServer(new SlotNode(plan.Id, plan.Server, CoreOf(rec["core"]!.ToString())), tag => SingboxOutbound.Build(plan, tag));
            }
            int port = 11820; var provider = ((JsonObject)s["provider"]!).ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
            var got = SlotRuntime.Plan(config, assignments, s["main"]?.ToString(), provider, "__app_nodes", () => port++, prefix => ($"u-{prefix}", $"p-{prefix}"), s["helpers_allowed"]!.GetValue<bool>());
            SlotRuntime.EnsureHelperDirectRoutes(config, got, (core, slot) => $@"C:\\runtime\\slots\\{SlotRuntime.HelperCoreName(core)}-slot-{slot}.exe");
            Assert.True(JsonNode.DeepEquals(s["runtime"], config), "the runtime config differs from Python");
            var want = ((JsonArray)s["plans"]!).Cast<JsonObject>().ToList(); Assert.Equal(want.Count, got.Count);
            for (int i = 0; i < want.Count; i++)
            {
                var w = want[i]; var g = got[i]; Assert.Equal(w["slot"]!.ToString(), g.SlotId); Assert.Equal(w["member"]!.ToString(), g.MemberTag); Assert.Equal(w["note"]!.ToString(), g.Note); Assert.Equal(w["server"]?.ToString(), g.ServerId);
                Assert.Equal(w["relay"]!["tag"]!.ToString(), g.Relay!.Tag); Assert.Equal(w["relay"]!["port"]!.GetValue<int>(), g.Relay.Port); Assert.Equal(w["relay"]!["user"]!.ToString(), g.Relay.Username); Assert.Equal(w["relay"]!["password"]!.ToString(), g.Relay.Password);
                if (w["helper"] is JsonObject h) { Assert.NotNull(g.Helper); Assert.Equal(h["node"]!.ToString(), g.Helper!.NodeId); Assert.Equal(h["port"]!.GetValue<int>(), g.Helper.RelayPort); Assert.Equal(h["user"]!.ToString(), g.Helper.Username); Assert.Equal(h["password"]!.ToString(), g.Helper.Password); Assert.Equal(h["core"]!.ToString(), g.Helper.Core == ProtocolCore.Hysteria ? "hysteria" : "xray"); helpers++; }
                else Assert.Null(g.Helper);
                members.Add(g.MemberTag.Split('/')[0]);
            }
        }
        Assert.True(helpers > 10 && members.Contains("__app_nodes") && members.Any(m => m.StartsWith("zapret-slot-out-")) && members.Contains("proxy") && members.Any(m => m.StartsWith("zapret-slot-relay-")), $"{helpers} helpers; members {string.Join(",", members)}");
    }

    [Fact]
    public void The_Xray_helper_config_equals_Python()
    {
        foreach (var rec in Items("xray_helper"))
            Assert.True(JsonNode.DeepEquals(rec["config"], SlotRuntime.XrayHelperConfig(new SlotHelper(ProtocolCore.Xray, "x", 11833, "hu", "hp"), new JsonObject { ["protocol"] = "vless", ["tag"] = "x", ["settings"] = new JsonObject() })));
    }
}
