using System.Text.Json.Nodes;
using Kvn.Cores; using Kvn.Import; using Kvn.Routing; using Kvn.Runtime; using Xunit;
namespace Kvn.Tests;

/// The helper's own server stays out of the TUN (HelperOutsideTun): the real TUN plan of the real NaiveProxy key, the server's real addresses from the trusted DNS, the real `sing-box check`.
public class HelperOutsideTunTests
{
    static string Exe => Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe");

    [RealNaiveSlotFact(needCore: true)]
    public async Task The_naive_server_addresses_leave_the_tun_and_the_real_core_accepts_the_config()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-helperout-" + Guid.NewGuid().ToString("N")[..8]);
        var plan = RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-out"), new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        var config = (JsonObject)plan["singbox_config"]!; var host = plan["naive_sidecar"]!["server_host"]!.ToString();
        var addresses = (await new BootstrapDns().ResolveAsync(host)).Addresses; Assert.NotEmpty(addresses);
        Assert.Equal("direct", HelperOutsideTun.RuleOutbound(config, bundle.Naive));   // the fallback rule is still there
        int added = HelperOutsideTun.Apply(config, bundle.Naive, addresses); Assert.Equal(addresses.Distinct().Count(), added);
        var excluded = config["inbounds"]!.AsArray().OfType<JsonObject>().First(i => i["type"]?.ToString() == "tun")["route_exclude_address"]!.AsArray().Select(x => x!.ToString()).ToList();
        Assert.All(addresses, a => Assert.Contains(excluded, c => c.StartsWith(a + "/")));
        Assert.Equal(0, HelperOutsideTun.Apply(config, bundle.Naive, addresses));   // idempotent
        var (level, message) = await ConfigCheck.CheckTextAsync(Exe, config.ToJsonString(), work); Assert.True(level == "success", message);
    }

    [RealNaiveSlotFact(needCore: true)]
    public void With_the_WARP_entry_the_helper_stays_captured_for_its_hop_and_without_a_tun_nothing_changes()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-helperout-" + Guid.NewGuid().ToString("N")[..8]);
        var node = PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-out");
        var tun = (JsonObject)RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json")["singbox_config"]!;
        // the hop takes the helper's rule (WarpEntry points the process rule to its endpoint instead of `direct`)
        tun["route"]!["rules"]!.AsArray().OfType<JsonObject>().First(r => r["process_path"] is JsonArray pp && pp.Any(x => x!.ToString() == bundle.Naive))["outbound"] = WarpEntry.Tag;
        Assert.Equal(0, HelperOutsideTun.Apply(tun, bundle.Naive, new[] { "203.0.113.7" }));
        var proxy = (JsonObject)RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json")["singbox_config"]!;
        Assert.Equal(0, HelperOutsideTun.Apply(proxy, bundle.Naive, new[] { "203.0.113.7" }));
    }
}
