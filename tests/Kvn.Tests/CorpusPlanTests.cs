using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The runtime plans of the link corpus (VMess/Trojan on Xray, Shadowsocks/SOCKS/HTTP/TUIC/Hysteria/anytls on sing-box, NaiveProxy on the stock
/// client) against what the Python planner makes of the same nodes, in TUN and proxy mode, with deterministic ports and credentials.
/// Parity with the reference planner on the shipped template; the real subscription holds none of these protocols, so no live server is involved.
public class CorpusPlanTests
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "corpus");

    [Fact]
    public void Every_corpus_node_gets_the_same_plan_as_in_python_in_tun_and_proxy_mode()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!.AsObject(); var env0 = golden["env"]!.AsObject();
        var templateText = File.ReadAllText(Path.Combine(Dir, "template.json"));
        var doc = SingboxContracts.Parse("default.json", templateText); Assert.Equal(env0["text_hash"]!.ToString(), doc.TextHash);
        var paths = env0["paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
        var problems = new List<string>(); int count = 0; var outcomes = new SortedDictionary<string, int>();
        foreach (var rec in golden["records"]!.AsArray())
        {
            int i = rec!["i"]!.GetValue<int>(); var mode = rec["mode"]!.ToString(); var scheme = rec["scheme"]!.ToString(); count++;
            var env = new DeterministicEnvironment(new SpeedTestPaths(env0["speed_test_xray"]!.ToString(), env0["speed_test_hysteria"]!.ToString(), env0["speed_test_singbox"]!.ToString()), paths);
            var node = PlanNode.From(LinkParser.ParseSingle(rec["link"]!.ToString()), $"corpus-{i}"); string tag = $"#{i} {scheme} [{mode}]";
            JsonObject? plan = null; string? failure = null;
            try
            {
                var src = env0["template_path"]!.ToString();
                plan = mode switch
                {
                    "tun" => RuntimePlanner.PlanTun(doc, node, env, src), "proxy" => RuntimePlanner.PlanProxy(doc, node, env, src),
                    "tun-lan-v6" => RuntimePlanner.PlanTun(doc, node, env, src, shareLan: true, ipv6First: true), "proxy-v6" => RuntimePlanner.PlanProxy(doc, node, env, src, ipv6First: true),
                    _ => throw new InvalidOperationException("unknown mode " + mode),
                };
            }
            catch (Exception e) when (e is ArgumentException or NotPortedException) { failure = e.Message; }
            if (rec["error"] is not null)
            {
                if (plan is not null) problems.Add($"{tag}: python refuses ({rec["error"]}), c# plans");
                else if (rec["message"]!.ToString() != failure) problems.Add($"{tag}: refused with another message");
                continue;
            }
            if (plan is null) { problems.Add($"{tag}: python plans, c# refuses: {failure}"); continue; }
            outcomes[plan["outcome"]!.ToString()] = outcomes.GetValueOrDefault(plan["outcome"]!.ToString()) + 1;
            problems.AddRange(JsonDiff.Paths(rec["plan"], plan, tag).Take(6));
            var tcp = rec["alloc"]!["tcp"]!.AsArray().Select(x => (x![0]!.GetValue<int>(), x[1]!.GetValue<int>())).ToList();
            if (!tcp.SequenceEqual(env.TcpCalls)) problems.Add($"{tag}: port allocation calls");
            if (rec["alloc"]!["creds"]!.GetValue<int>() != env.CredentialCount || rec["alloc"]!["udp"]!.GetValue<int>() != env.UdpCount) problems.Add($"{tag}: credential/udp allocation count");
        }
        Assert.True(count > 30, "the plan corpus is missing or too small");
        Assert.True(problems.Count == 0, $"{problems.Count} differences over {count} plans ({string.Join(", ", outcomes.Select(o => o.Key + " " + o.Value))}):\n" + string.Join("\n", problems.Take(30)));
    }
}
