using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Routing;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Field report 2026-12-03: every connect failed with «sing-box: [0000] create service: initialize router: parse rule[15]: missing outbound field». A rule with action `route` and no outbound
/// (an editor that switched the action, a hand edit, an AI-made config) stops the whole core. Proven with the REAL template, a REAL rule of it damaged exactly that way, the REAL planner and
/// the REAL `sing-box check`: the damaged runtime config is refused by the core, the guarded one is accepted, and only that rule is gone.
[Collection("RealCores")]
public class RouteGuardTests
{
    static PlanNode Vless() => PlanNode.From(RealData.ImportAll().First(x => x.source == "vless").node, "guard-vless");
    static string Exe => Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe");

    static (JsonObject Config, int Rules) Plan(Action<JsonObject> damage)
    {
        var template = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; damage(template);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", template.ToJsonString()), Vless(), new SystemPlanEnvironment(new CoreBundle(RealCoreFactAttribute.CoreDir), Path.Combine(Path.GetTempPath(), "kvn-guard-" + Guid.NewGuid().ToString("N")[..8])), "default.json");
        var config = (JsonObject)plan["singbox_config"]!; return (config, config["route"]!["rules"]!.AsArray().Count);
    }

    /// The first rule of the person's template that routes to an outbound by a domain list: its outbound is taken away (the action stays `route`).
    static void DropOutboundOfADomainRule(JsonObject template)
    {
        var rule = template["route"]!["rules"]!.AsArray().OfType<JsonObject>().First(r => r["domain_suffix"] is not null && r["outbound"] is not null);
        rule.Remove("outbound");
    }

    [RealCoreFact]
    public async Task A_route_rule_without_an_outbound_stops_the_real_core_and_the_guard_leaves_only_that_rule_out()
    {
        var (damaged, before) = Plan(DropOutboundOfADomainRule);
        var work = Path.Combine(Path.GetTempPath(), "kvn-guard-check"); 
        var (level, message) = await ConfigCheck.CheckTextAsync(Exe, damaged.ToJsonString(), work);
        Assert.Equal("error", level); Assert.Contains("missing outbound", message);   // the field failure, reproduced by the real core
        var dropped = RouteGuard.DropRulesWithoutOutbound(damaged);
        Assert.Single(dropped); Assert.Contains("не указан выход", dropped[0]); Assert.Contains("domain_suffix", dropped[0]);
        Assert.Equal(before - 1, damaged["route"]!["rules"]!.AsArray().Count);
        var (okLevel, okMessage) = await ConfigCheck.CheckTextAsync(Exe, damaged.ToJsonString(), work);
        Assert.True(okLevel == "success", okMessage);
    }

    [RealCoreFact]
    public void A_healthy_plan_is_left_exactly_as_it_is()
    {
        var (config, _) = Plan(_ => { }); var before = config.ToJsonString();
        Assert.Empty(RouteGuard.DropRulesWithoutOutbound(config));
        Assert.Equal(before, config.ToJsonString());
    }

    [RealCoreFact]
    public async Task A_rule_naming_an_outbound_that_does_not_exist_is_left_out_too()
    {
        var (config, before) = Plan(t => t["route"]!["rules"]!.AsArray().OfType<JsonObject>().First(r => r["domain_suffix"] is not null && r["outbound"] is not null)["outbound"] = "removed-outbound");
        var (level, _) = await ConfigCheck.CheckTextAsync(Exe, config.ToJsonString(), Path.Combine(Path.GetTempPath(), "kvn-guard-check"));
        Assert.Equal("error", level);
        var dropped = RouteGuard.DropRulesWithoutOutbound(config); Assert.Single(dropped); Assert.Contains("removed-outbound", dropped[0]);
        Assert.Equal(before - 1, config["route"]!["rules"]!.AsArray().Count);
        var (okLevel, okMessage) = await ConfigCheck.CheckTextAsync(Exe, config.ToJsonString(), Path.Combine(Path.GetTempPath(), "kvn-guard-check")); Assert.True(okLevel == "success", okMessage);
    }
}
