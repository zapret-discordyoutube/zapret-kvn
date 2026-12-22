using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

public class ContractLayerTests
{
    static (SingboxDocument doc, JsonObject golden) Load()
    {
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        return (doc, JsonNode.Parse(RealData.Text("contracts.json"))!.AsObject());
    }
    static DeterministicEnvironment Env(JsonObject golden) { var e = golden["env"]!; return new DeterministicEnvironment(new SpeedTestPaths(e["speed_test_xray"]!.ToString(), e["speed_test_hysteria"]!.ToString(), e["speed_test_singbox"]!.ToString())); }

    [RealDataFact]
    public void Template_hash_matches_python()
    {
        var (doc, golden) = Load(); Assert.Equal(golden["env"]!["text_hash"]!.ToString(), doc.TextHash);   // same bytes, same SHA-256 as `parse_singbox_document`
    }

    [RealDataFact]
    public void Contract_layer_equals_python_for_tun_and_proxy()
    {
        var (doc, golden) = Load(); var problems = new List<string>();
        foreach (var rec in golden["records"]!.AsArray())
        {
            var mode = rec!["mode"]!.ToString(); var env = Env(golden);
            var (runtime, sel, clash) = mode == "tun" ? SingboxContracts.ApplyForTun(doc, env) : SingboxContracts.ApplyForProxy(doc, env, shareLan: true);
            var expected = rec["payload"]!.DeepClone(); if (mode != "tun" && expected is JsonObject e) SingboxContracts.UnbindProxyMode(e);   // documented divergence 0.9.26 (CorpusPlanTests): proxy mode does not tie the core's sockets to an interface
            problems.AddRange(JsonDiff.Paths(expected, runtime, $"[{mode}].payload"));
            var s = rec["selection"]!;
            if (s["socks_port"]!.GetValue<int>() != sel.SocksPort || s["http_port"]!.GetValue<int>() != sel.HttpPort || s["requested_socks_port"]!.GetValue<int>() != sel.RequestedSocksPort) problems.Add($"[{mode}] selection");
            if (rec["clash_api_port"]!.GetValue<int>() != clash) problems.Add($"[{mode}] clash port");
            var tcp = rec["alloc"]!["tcp"]!.AsArray().Select(x => (x![0]!.GetValue<int>(), x[1]!.GetValue<int>())).ToList();
            if (!tcp.SequenceEqual(env.TcpCalls)) problems.Add($"[{mode}] port allocation calls");
            if (rec["alloc"]!["tun"]!.GetValue<int>() != env.TunCount) problems.Add($"[{mode}] tun name count");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences: " + string.Join("; ", problems.Take(20)));
    }
}
