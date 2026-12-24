using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Services;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// Needs the real sing-box template and a real NaiveProxy test key (`~/.config/kvn-test-naive-*`, never printed); `needCore`: also the real core bundle. Without them the test is skipped, which is an honest "unproven".
public sealed class RealNaiveSlotFactAttribute : FactAttribute
{
    static string Config => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    /// The real keys, the one that answered best in earlier runs first.
    public static IReadOnlyList<string> KeyFiles => Directory.Exists(Config) ? Directory.GetFiles(Config, "kvn-test-naive-*").OrderBy(f => f.EndsWith("rufristal-key") ? 0 : 1).ThenBy(f => f).ToList() : new List<string>();
    public static string KeyText(int index) => File.ReadAllText(KeyFiles[Math.Min(index, KeyFiles.Count - 1)]).Trim();
    public RealNaiveSlotFactAttribute(bool needCore = false)
    {
        if (!RealData.Available || KeyFiles.Count == 0) Skip = "no real template or no real NaiveProxy test key here";
        else if (needCore && !File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "naive.exe"))) Skip = "no real core bundle here";
    }
}

/// NaiveProxy as a service slot on Windows (owner 2026-12-03: parity with Android 0.6.85): the Services page offers it, the plan puts a `naive.exe` of its own behind the slot's loopback relay, the slot's DNS answers IPv4 only,
/// and a real `naive.exe` started the way the session starts it carries a real HTTPS request. Every test reads a real key; none builds a key by hand.
[Collection("RealCores")]
public class NaiveSlotTests
{
    const int SlotKeyIndex = 0;
    static PlanNode RealNode(int index = 0) => PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(index)), "naive-" + index);

    static JsonObject TemplateWithSlot(params string[] slots) => SlotConfig.Apply((JsonObject)JsonNode.Parse(RealData.Text("template.json"))!, slots);

    [RealNaiveSlotFact]
    public void A_real_Naive_key_can_carry_a_slot_and_AWG_still_cannot()
    {
        var naive = RealNode(); Assert.Equal(ProtocolCore.Naive, naive.Core);
        Assert.True(new SlotNode(naive.Id, naive.Server, naive.Core).SlotCapable);
        Assert.False(new SlotNode("a", "h", ProtocolCore.Amnezia).SlotCapable);
        Assert.True(new Kvn.Core.ServerItem { Core = "naive" }.SlotCapable && new Kvn.Core.ServerItem { Core = "Naive" }.SlotCapable && !new Kvn.Core.ServerItem { Core = "amnezia" }.SlotCapable);   // what the Services page lists
    }

    [RealNaiveSlotFact]
    public void The_plan_puts_a_naive_helper_behind_the_slot_relay_with_a_direct_route_for_its_own_copy()
    {
        var node = RealNode(); var config = TemplateWithSlot("youtube"); var slotNode = new SlotNode(node.Id, node.Server, node.Core);
        var plans = SlotRuntime.Plan(config, new Dictionary<string, SlotServer?> { ["youtube"] = new SlotServer(slotNode, _ => throw new InvalidOperationException("a Naive slot has no sing-box outbound")) }, "main", new Dictionary<string, string>(), "__app_nodes", () => 11820, p => ($"u-{p}", $"p-{p}"));
        var plan = Assert.Single(plans);
        Assert.Equal(ProtocolCore.Naive, plan.Helper!.Core); Assert.Equal(node.Id, plan.Helper.NodeId); Assert.Equal(plan.Relay!.Tag, plan.MemberTag); Assert.Equal(11820, plan.Helper.RelayPort);
        SlotRuntime.EnsureHelperDirectRoutes(config, plans, (core, slot) => $@"C:\runtime\slots\{SlotRuntime.HelperCoreName(core)}-slot-{slot}.exe");
        var rule = ((JsonArray)config["route"]!["rules"]!).OfType<JsonObject>().First(r => r["process_path"] is JsonArray);
        Assert.Contains(@"C:\runtime\slots\naive-slot-youtube.exe", ((JsonArray)rule["process_path"]!).Select(x => x!.ToString()));
        Assert.Equal("direct", rule["outbound"]!.ToString());
        // with the helpers not allowed (WARP entry in proxy mode) the slot follows the main server and says why, like Hysteria2 and Xray
        var held = SlotRuntime.Plan(TemplateWithSlot("youtube"), new Dictionary<string, SlotServer?> { ["youtube"] = new SlotServer(slotNode, _ => throw new InvalidOperationException()) }, "main", new Dictionary<string, string>(), "__app_nodes", () => 11821, p => ("u", "p"), helpersAllowed: false);
        Assert.Equal("proxy", held[0].MemberTag); Assert.Equal(SlotRuntime.HelperFollowsMain, held[0].Note);
    }

    [RealNaiveSlotFact]
    public void The_DNS_of_a_slot_that_carries_a_Naive_server_never_hands_out_IPv6_answers()
    {
        var config = TemplateWithSlot("youtube"); Assert.True(SlotRuntime.SlotsAnswerIpv4Only(config, new[] { "youtube" }), "the general strategy of the template speaks for the slot too");
        ((JsonObject)config["dns"]!).Remove("strategy");   // the apps may use IPv6
        foreach (var rule in config["dns"]!["rules"]!.AsArray().OfType<JsonObject>().Where(r => r["server"]?.ToString() == SlotConfig.DnsTag("youtube"))) rule.Remove("strategy");   // the person's template had no strategy
        Assert.False(SlotRuntime.SlotsAnswerIpv4Only(config, new[] { "youtube" }));
        Assert.True(SlotRuntime.ForceIpv4Dns(config, "youtube") > 0);
        Assert.True(SlotRuntime.SlotsAnswerIpv4Only(config, new[] { "youtube" }));
        Assert.Equal(0, SlotRuntime.ForceIpv4Dns(config, "youtube"));   // already there: nothing changes
        // written for the core's new DNS mode it is still the same promise: a server may be moved into the running slot
        var written = (JsonObject)config.DeepClone(); Assert.True(DnsRuleStrategy.Apply(written) is { Paired: > 0, Left: 0 }); Assert.True(SlotRuntime.SlotsAnswerIpv4Only(written, new[] { "youtube" }));
        Assert.False(SlotRuntime.SlotsAnswerIpv4Only(config, new[] { "no-such-slot" }));   // no rule is not a proof
        // the other slot's rules are not touched
        var two = TemplateWithSlot("youtube", "openai"); ((JsonObject)two["dns"]!).Remove("strategy"); foreach (var rule in two["dns"]!["rules"]!.AsArray().OfType<JsonObject>().Where(r => r["server"] is not null)) rule.Remove("strategy");
        SlotRuntime.ForceIpv4Dns(two, "youtube"); Assert.True(SlotRuntime.SlotsAnswerIpv4Only(two, new[] { "youtube" })); Assert.False(SlotRuntime.SlotsAnswerIpv4Only(two, new[] { "openai" }));
    }

    [RealNaiveSlotFact]
    public void A_Naive_server_moves_into_a_running_slot_without_a_restart_only_when_the_slot_DNS_is_IPv4_only()
    {
        var node = RealNode(); var naive = new SlotNode(node.Id, node.Server, node.Core); var hysteria = new SlotNode("h", "h.example", ProtocolCore.Hysteria);
        var dir = Path.Combine(Path.GetTempPath(), "kvn-naiveslot-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var ipv4 in new[] { false, true })
        {
            var slots = new SlotRuntimeService(new ConnectionSession(new CoreBundle(dir), dir), Array.Empty<SlotRuntimePlan>(), 9090, new Dictionary<string, string>(), "main", slotsAnswerIpv4Only: ipv4);
            Assert.Equal(ipv4, slots.CanMoveHot(naive)); Assert.True(slots.CanMoveHot(hysteria));   // Hysteria2 does not depend on it
        }
    }

    [RealNaiveSlotFact]
    public void The_helper_config_is_the_keys_own_loopback_listener_and_proxy_and_the_key_secret_is_known_to_the_redactor()
    {
        var node = RealNode(); var key = NaiveKey.Parse(node.Link!); var dir = Path.Combine(Path.GetTempPath(), "kvn-naiveslot-" + Guid.NewGuid().ToString("N")[..8]);
        var slots = new SlotRuntimeService(new ConnectionSession(new CoreBundle(dir), dir), Array.Empty<SlotRuntimePlan>(), 9090, new Dictionary<string, string>(), "main");
        var config = slots.HelperConfig(new SlotHelper(ProtocolCore.Naive, node.Id, 11830, "slotuser", "slotpass"), node);
        Assert.Equal(key.HelperConfig(11830, "slotuser", "slotpass").ToJsonString(), config.ToJsonString());
        Assert.Equal("socks://slotuser:slotpass@127.0.0.1:11830", config["listen"]!.ToString());
        Assert.Null(config["host-resolver-rules"]);   // the address is pinned when the process starts (trusted DNS), not in the plan
        Assert.Throws<ArgumentException>(() => slots.HelperConfig(new SlotHelper(ProtocolCore.Naive, "x", 11831, "u", "p"), node with { Link = "https://not-a-naive-key.example/" }));
    }

    /// A REAL `naive.exe` of a slot, started the way the session starts it (its own copy, the address pinned from the trusted DNS to IPv4, the config file deleted after the launch), behind a REAL main connection:
    /// one real HTTPS request goes through the slot relay to the internet, the key's secret reaches no log line, and nothing outlives the helper.
    [RealNaiveSlotFact(needCore: true)]
    public async Task A_real_naive_exe_of_a_slot_carries_a_real_HTTPS_request_and_leaves_nothing_behind()
    {
        var main = RealNode(0); var slot = RealNode(SlotKeyIndex); var key = NaiveKey.Parse(slot.Link!);   // the key that answered directly in every earlier run carries the slot: this test is about the slot path, not about which test key is alive
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-naiveslot-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, main, new SystemPlanEnvironment(bundle, work), "default.json");
        var slotDir = Path.Combine(work, "slot-helpers"); var runtime = Path.Combine(work, "runtime");
        await using var session = new ConnectionSession(bundle, runtime, new BootstrapDns()) { SlotHelperDirectory = slotDir };
        var lines = new List<string>(); session.Event += e => { lock (lines) lines.Add(e.Text ?? ""); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(240)); await session.StartAsync(plan, cts.Token);
        ManagedProcess? helper = null; string? failure = null;
        try
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start(); int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            string user = "slotu", pass = "slotp-" + Guid.NewGuid().ToString("N")[..10];
            helper = await session.StartSlotHelperAsync(ProtocolCore.Naive, "youtube", key.HelperConfig(port, user, pass), port, cts.Token, key.Secrets());
            Assert.True(File.Exists(Path.Combine(slotDir, "naive-slot-youtube.exe")), "the slot runs from its own copy of naive.exe");
            Assert.False(File.Exists(Path.Combine(runtime, "naive-slot-youtube.json")), "the config holds the key's secret: it is deleted once the helper has started");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30); var errors = new List<string>();
            foreach (var (host, path) in new[] { ("www.google.com", "/generate_204"), ("connectivitycheck.gstatic.com", "/generate_204"), ("cp.cloudflare.com", "/generate_204") }.Concat(Enumerable.Repeat(("www.google.com", "/generate_204"), 6)))
            {
                var outcome = await Socks5Probe.HttpsAsync(port, user, pass, host, path, TimeSpan.FromSeconds(6), cts.Token);
                if (outcome is null) { failure = null; break; }
                failure = outcome; errors.Add(host + ": " + outcome); if (DateTime.UtcNow > deadline) break; await Task.Delay(1000, cts.Token);
            }
            Assert.True(failure is null, "no request went through the slot's naive.exe: " + string.Join("; ", errors) + " || helper log: " + string.Join(" | ", lines.TakeLast(12).Select(l => l.Length > 240 ? l[..240] : l)));
            lock (lines) foreach (var l in lines) foreach (var secret in key.Secrets().Where(s => s.Length >= 6)) Assert.DoesNotContain(secret, l);
        }
        finally
        {
            if (helper is not null) await session.StopSlotHelperAsync(helper);
            await session.StopAsync();
        }
        await Task.Delay(700);
        Assert.Equal(0, System.Diagnostics.Process.GetProcessesByName("naive-slot-youtube").Length);
    }
}

public sealed class RealTemplateFactAttribute : FactAttribute { public RealTemplateFactAttribute() { if (!RealData.Available) Skip = "no real template here"; } }

/// A slot that starts on the main server can be moved to a Hysteria2, Xray or Naive server while the connection runs (SlotRuntimeService.MoveAsync): the helper's own connection to its server must be routed DIRECT from
/// the first second, so the rule for every helper copy is in the launch config, not only for the helpers that happen to run at launch.
public class SlotHelperRouteTests
{
    static string Exe(ProtocolCore core, string slot) => $@"C:\runtime\slots\{SlotRuntime.HelperCoreName(core)}-slot-{slot}.exe";

    [RealTemplateFact]
    public void Every_helper_copy_of_every_ticked_slot_is_routed_direct_even_when_no_helper_runs_at_launch()
    {
        var config = SlotConfig.Apply((JsonObject)JsonNode.Parse(RealData.Text("template.json"))!, new[] { "youtube", "openai" });
        var plans = SlotRuntime.Plan(config, new Dictionary<string, SlotServer?>(), "main", new Dictionary<string, string>(), "__app_nodes", () => 11840, p => ("u", "p"));
        Assert.All(plans, p => Assert.Null(p.Helper));   // every slot follows the main server at launch
        SlotRuntime.EnsureSlotHelperCopiesDirect(config, plans, Exe);
        var rules = ((JsonArray)config["route"]!["rules"]!).OfType<JsonObject>().Where(r => r["process_path"] is JsonArray pp && pp.Any(x => x!.ToString().Contains("-slot-"))).ToList();
        var rule = Assert.Single(rules); Assert.Equal("direct", rule["outbound"]!.ToString());
        var paths = ((JsonArray)rule["process_path"]!).Select(x => x!.ToString()).ToHashSet();
        foreach (var slot in new[] { "youtube", "openai" }) foreach (var core in SlotRuntime.HelperCores) Assert.Contains(Exe(core, slot), paths);
        Assert.Equal(6, paths.Count);
        Assert.Equal(0, ((JsonArray)config["route"]!["rules"]!).IndexOf(rule));   // ahead of the user's routing
        // running it again changes nothing
        var before = config.ToJsonString(); SlotRuntime.EnsureSlotHelperCopiesDirect(config, plans, Exe); Assert.Equal(before, config.ToJsonString());
    }
}
