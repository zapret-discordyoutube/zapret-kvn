using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The recorded Python plans hold the nested Xray settings; the planner writes the flat ones since 1.0.12 (Xray 26.12.22 removed the nested form). The recording is brought to the flat form here, by code of its own and not by `XraySettings`, so the test compares two implementations.
/// The corpora in the repository were rewritten once by tools/golden_xray_flat.py; this recording is private data on the test PC.
static class FlatXrayDivergence
{
    public static JsonNode? Expected(JsonNode? plan)
    {
        var copy = plan?.DeepClone(); if (copy?["xray_sidecar"]?["config"]?["outbounds"] is not JsonArray outbounds) return copy;
        foreach (var settings in outbounds.Select(o => o!["settings"]).OfType<JsonObject>())
        {
            var name = settings.ContainsKey("vnext") ? "vnext" : "servers"; if (settings[name] is not JsonArray list) continue;
            var server = list.Single()!.DeepClone().AsObject(); settings.Remove(name);
            var user = (server["users"] as JsonArray)?.Single()!.DeepClone().AsObject(); server.Remove("users");
            foreach (var part in new[] { server, user }) if (part is not null) foreach (var (key, value) in part) settings[key] = value?.DeepClone();
        }
        return copy;
    }
}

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
            var plan = mode == "tun" ? RuntimePlanner.PlanTun(doc, node, env, env0["template_path"]!.ToString()) : RuntimePlanner.PlanProxy(doc, node, env, env0["template_path"]!.ToString(), shareLan: true);
            problems.AddRange(JsonDiff.Paths(FlatXrayDivergence.Expected(NaiveDivergence.Expected(rec["plan"])), plan, $"#{i}[{mode}]")); checkedCount++;   // the documented IPv6 refusal (CorpusPlanTests)
            var tcp = rec["alloc"]!["tcp"]!.AsArray().Select(x => (x![0]!.GetValue<int>(), x[1]!.GetValue<int>())).ToList();
            if (!tcp.SequenceEqual(env.TcpCalls)) problems.Add($"#{i}[{mode}] port allocation calls");
            if (rec["alloc"]!["creds"]!.GetValue<int>() != env.CredentialCount || rec["alloc"]!["udp"]!.GetValue<int>() != env.UdpCount) problems.Add($"#{i}[{mode}] credential/udp allocation count");
        }
        Assert.True(checkedCount > 0, "no recorded plans for " + source);
        Assert.True(problems.Count == 0, $"{problems.Count} differences over {checkedCount} plans: " + string.Join("; ", problems.Take(24)));
    }

    [RealDataFact]
    public void The_chosen_local_proxy_ports_go_into_the_real_plan_and_a_port_that_is_really_busy_moves_both_by_two()
    {
        var contracts = JsonNode.Parse(RealData.Text("contracts.json"))!.AsObject(); var env0 = contracts["env"]!.AsObject(); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var imported = RealData.ImportAll(); var node = PlanNode.From(imported.First(x => x.node.Scheme == "vless").node, "real-port");
        var env = Env(env0); env.RequestedProxyPorts = (2080, 2081); var plan = RuntimePlanner.PlanProxy(doc, node, env, env0["template_path"]!.ToString());
        Assert.Equal(2080, plan["socks_port"]!.GetValue<int>()); Assert.Equal(2081, plan["http_port"]!.GetValue<int>());
        var listen = plan["singbox_config"]!["inbounds"]!.AsArray().Select(i => i!["listen_port"]?.GetValue<int>() ?? 0).ToList(); Assert.Contains(2080, listen); Assert.Contains(2081, listen);
        // the production environment on a REAL socket: occupy 2090 and the planner moves both ports by two (2092 / 2093), not only the busy one
        var dir = Path.Combine(Path.GetTempPath(), "kvn-ports-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        using var busy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 2090) { ExclusiveAddressUse = true }; busy.Start();
        try
        {
            var real = new Kvn.Cores.SystemPlanEnvironment(new Kvn.Cores.CoreBundle(dir), dir) { RequestedProxyPorts = (2090, 2091) };
            var shifted = RuntimePlanner.PlanProxy(doc, node, real, env0["template_path"]!.ToString());
            Assert.Equal(2092, shifted["socks_port"]!.GetValue<int>()); Assert.Equal(2093, shifted["http_port"]!.GetValue<int>()); Assert.Equal(2090, shifted["requested_socks_port"]!.GetValue<int>());
        }
        finally { busy.Stop(); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [RealDataFact] public void VLESS_hybrid_xray_plans_equal_python_for_every_real_node_in_tun_and_proxy() => CheckSource("vless");
    [RealDataFact] public void AmneziaWG_plans_equal_python_for_the_real_node_in_tun_and_proxy() => CheckSource("awg");
    [RealDataFact] public void Hysteria2_plans_equal_python_for_every_real_node_in_tun_and_proxy() => CheckSource("hysteria2");
}
