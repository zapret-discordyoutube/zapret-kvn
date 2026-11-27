using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Core-specific runtime plans against the plans the Python planner recorded for the real nodes (deterministic ports and credentials).
public class SidecarPlanTests
{
    static DeterministicEnvironment Env(JsonObject env)
    {
        var paths = env["paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
        return new DeterministicEnvironment(new SpeedTestPaths(env["speed_test_xray"]!.ToString(), env["speed_test_hysteria"]!.ToString(), env["speed_test_singbox"]!.ToString()), paths);
    }

    static void CheckSource(string source)
    {
        var contracts = JsonNode.Parse(RealData.Text("contracts.json"))!.AsObject(); var env0 = contracts["env"]!.AsObject();
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); Assert.Equal(env0["text_hash"]!.ToString(), doc.TextHash);
        var plans = JsonNode.Parse(RealData.Text("plans.json"))!["records"]!.AsArray(); var imported = RealData.ImportAll(); var problems = new List<string>(); int checkedCount = 0;
        foreach (var rec in plans.Where(r => r!["source"]!.ToString() == source))
        {
            int i = rec!["i"]!.GetValue<int>(); var mode = rec["mode"]!.ToString(); var env = Env(env0); var node = PlanNode.From(imported[i].node, $"real-{i}");
            var plan = mode == "tun" ? RuntimePlanner.PlanTun(doc, node, env, env0["template_path"]!.ToString()) : RuntimePlanner.PlanProxy(doc, node, env, env0["template_path"]!.ToString());
            problems.AddRange(JsonDiff.Paths(rec["plan"], plan, $"#{i}[{mode}]")); checkedCount++;
            var tcp = rec["alloc"]!["tcp"]!.AsArray().Select(x => (x![0]!.GetValue<int>(), x[1]!.GetValue<int>())).ToList();
            if (!tcp.SequenceEqual(env.TcpCalls)) problems.Add($"#{i}[{mode}] port allocation calls");
            if (rec["alloc"]!["creds"]!.GetValue<int>() != env.CredentialCount || rec["alloc"]!["udp"]!.GetValue<int>() != env.UdpCount) problems.Add($"#{i}[{mode}] credential/udp allocation count");
        }
        Assert.True(checkedCount > 0, "no recorded plans for " + source);
        Assert.True(problems.Count == 0, $"{problems.Count} differences over {checkedCount} plans: " + string.Join("; ", problems.Take(24)));
    }

    [RealDataFact] public void VLESS_hybrid_xray_plans_equal_python_for_every_real_node_in_tun_and_proxy() => CheckSource("vless");
    [RealDataFact] public void AmneziaWG_plans_equal_python_for_the_real_node_in_tun_and_proxy() => CheckSource("awg");
    [RealDataFact] public void Hysteria2_plans_equal_python_for_every_real_node_in_tun_and_proxy() => CheckSource("hysteria2");
}
