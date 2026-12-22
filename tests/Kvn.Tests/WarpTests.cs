using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Parity of the WARP entry hop with Python (tools/golden_warp.py): the plan of every protocol owner in TUN and proxy mode with the hop applied (outbounds chained, sidecar rules re-pointed, UDP relays for the Hysteria and
/// Amnezia helpers, the DNS rule for the names the hop dials, the account registration outbound, the endpoint), the refusals (Naive in the proxy mode), and the list of extra edges of the service header.
public class WarpTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "warp.golden.json")))!;
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "corpus");

    [Fact]
    public void The_plan_with_the_hop_equals_the_Python_plan_for_every_protocol_owner_in_both_modes()
    {
        var env0 = Golden["env_paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString()); var plans = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!["env"]!.AsObject();
        var doc = SingboxContracts.Parse("default.json", File.ReadAllText(Path.Combine(Dir, "template.json"))); var profile = Golden["profile"]!.ToString();
        var problems = new List<string>(); int hops = 0, refused = 0, relays = 0;
        var poolLinks = Golden["records"]!.AsArray().Select(r => r!["link"]!.ToString()).Distinct().Where(l => l.StartsWith("ss://") || l.StartsWith("socks")).Take(3).ToList();
        foreach (var rec in Golden["records"]!.AsArray())
        {
            int i = rec!["i"]!.GetValue<int>(); bool tun = rec["tun"]!.GetValue<bool>(); var tag = $"#{i} {rec["scheme"]} [{(tun ? "tun" : "proxy")}]";
            var env = new DeterministicEnvironment(new SpeedTestPaths(plans["speed_test_xray"]!.ToString(), plans["speed_test_hysteria"]!.ToString(), plans["speed_test_singbox"]!.ToString()), env0);
            var node = PlanNode.From(LinkParser.ParseSingle(rec["link"]!.ToString()), $"warp-{i}"); var pool = new List<PlanNode> { node }; for (int k = 0; k < poolLinks.Count; k++) pool.Add(PlanNode.From(LinkParser.ParseSingle(poolLinks[k]), $"warp-pool-{k}"));
            string? failure = null; JsonObject? plan = null;
            try
            {
                plan = tun ? RuntimePlanner.PlanTun(doc, node, env, "default.json", pool) : RuntimePlanner.PlanProxy(doc, node, env, "default.json", pool, shareLan: true);   // the old app always listened on all addresses in proxy mode (see CorpusPlanTests)
                WarpPlan.Apply(plan, profile, tun, env);
            }
            catch (Exception e) when (e is ArgumentException or NotPortedException) { failure = e.Message; }
            if (rec["error"] is not null)
            {
                refused++; if (failure is null) problems.Add($"{tag}: python refuses ({rec["error"]}), c# plans"); else if (failure != rec["message"]!.ToString()) problems.Add($"{tag}: another message: {failure}");
                continue;
            }
            if (plan is null) { problems.Add($"{tag}: python plans, c# refuses: {failure}"); continue; }
            if (PythonSocksTlsDivergence.Recorded(rec["after"])) { if (PythonSocksTlsDivergence.Problem(plan) is { } why) problems.Add($"{tag}: {why}"); continue; }   // the one documented divergence (see CorpusPlanTests)
            var after = (JsonObject)NaiveDivergence.Expected(rec["after"]!.AsObject())!; var got = new JsonObject();   // the documented naive DNS divergence (see CorpusPlanTests)
            foreach (var key in new[] { "singbox_config", "provider_payload", "xray_sidecar", "hysteria_sidecar", "amnezia_sidecar", "naive_sidecar", "warp_entry", "warp_udp_relays" }) got[key] = plan[key]?.DeepClone();
            problems.AddRange(JsonDiff.Paths(after, got, tag).Take(6));
            var hop = after["warp_entry"]!.AsObject(); if (hop["chained"]!.GetValue<int>() + hop["rerouted"]!.GetValue<int>() > 0) hops++; relays += after["warp_udp_relays"]!.AsArray().Count;
            if (rec["alloc"]!["udp"]!.GetValue<int>() != env.UdpCount) problems.Add($"{tag}: udp allocation count {env.UdpCount}");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences:\n" + string.Join("\n", problems.Take(14)));
        Assert.True(hops >= 30 && refused >= 1 && relays >= 2, $"the corpus must exercise the hop, a refusal and the UDP relays (hops {hops}, refused {refused}, relays {relays})");
    }

    [Fact]
    public void The_usable_edges_of_every_kind_of_list_equal_Python()
    {
        foreach (var rec in ((JsonArray)Golden["valid"]!).Cast<JsonObject>())
            Assert.True(JsonDiff.Paths(rec["output"], WarpEdges.Valid(rec["input"]?.DeepClone())).Count == 0, $"valid({rec["input"]?.ToJsonString()}) -> {WarpEdges.Valid(rec["input"]?.DeepClone()).ToJsonString()} vs {rec["output"]!.ToJsonString()}");
    }

    [Fact]
    public void The_header_of_edges_is_taken_written_kept_and_removed_like_in_Python()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-warp-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var profile = Path.Combine(dir, "warp-entry-profile.json");
        try
        {
            foreach (var rec in ((JsonArray)Golden["apply"]!).Cast<JsonObject>())
            {
                var headers = rec["headers"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString()); var name = rec["name"]!.ToString();
                Assert.True(rec["result"]!.ToString() == WarpEdges.Apply(headers, dir), $"{name}: result {rec["result"]}");
                var file = WarpEdges.EdgesPath(profile); var text = File.Exists(file) ? File.ReadAllText(file) : null;
                Assert.True((rec["file"]?.ToString()) == text, $"{name}: file {text} vs {rec["file"]}"); Assert.True(JsonDiff.Paths(rec["loaded"], WarpEdges.Load(profile)).Count == 0, $"{name}: loaded");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_hop_endpoint_carries_the_extra_edges_kept_for_the_account_and_nothing_else_uses_the_hop()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-warp-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var profile = Path.Combine(dir, "warp-entry-profile.json");
        try
        {
            File.WriteAllText(WarpEdges.EdgesPath(profile), "{\"v\":1,\"edges\":[{\"transport\":\"masque-http2\",\"address\":\"162.159.198.2\",\"port\":443,\"sni\":\"www.cloudflare.com\"},{\"transport\":\"x\",\"address\":\"1.1.1.1\"}]}");
            var payload = new JsonObject { ["outbounds"] = new JsonArray(new JsonObject { ["type"] = "shadowsocks", ["tag"] = "proxy", ["server"] = "203.0.113.5", ["server_port"] = 8388 }, new JsonObject { ["type"] = "direct", ["tag"] = "direct" }), ["route"] = new JsonObject { ["rules"] = new JsonArray(), ["final"] = "proxy" } };
            var result = WarpEntry.Apply(payload, profile); Assert.Equal(1, result.Chained); Assert.Equal(0, result.Rerouted);
            var hop = payload["endpoints"]!.AsArray().Cast<JsonObject>().Single(); Assert.Equal(WarpEntry.Tag, hop["tag"]!.ToString()); var extra = hop["extra_edges"]!.AsArray(); Assert.Single(extra); Assert.Equal("162.159.198.2", extra[0]!["address"]!.ToString());
            Assert.Empty(WarpEntry.Violations(payload));
            payload["route"]!["final"] = WarpEntry.Tag; Assert.Contains("route.final", Assert.Single(WarpEntry.Violations(payload)));   // the hop is never an exit
            payload["route"]!["final"] = "proxy"; ((JsonObject)payload["outbounds"]![1]!)["tag"] = WarpEntry.Tag; Assert.Single(WarpEntry.Violations(payload));   // nor a server of its own
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
