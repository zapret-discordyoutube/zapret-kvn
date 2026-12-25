using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The runtime plans of the link corpus (VMess/Trojan on Xray, Shadowsocks/SOCKS/HTTP/TUIC/Hysteria/anytls on sing-box, NaiveProxy on the stock
/// client) against what the Python planner makes of the same nodes, in TUN and proxy mode, with deterministic ports and credentials.
/// Parity with the reference planner on the shipped template; the real subscription holds none of these protocols, so no live server is involved.
/// The ONE place where the C# planner deliberately differs from the archived Python planner that recorded `plans.golden.json`: a SOCKS node inside TLS. Python gave it to sing-box with a `tls` field the real core refuses
/// (`decode config: outbounds[0].tls: json: unknown field "tls"`); C# gives it to Xray, whose `socks` outbound carries any transport (owner 2026-11-30). Records with that Python shape are checked for the Xray shape instead of for equality.
/// The second documented divergence (0.9.12, V6 0.9.13): while programs are told IPv4 only (the planner default), the C# planner refuses public IPv6 in the core (`Ipv6Refusal`), for every product.
/// The expected Python plan gets exactly this rule at the same place, everything else is still compared byte for byte.
/// The third (0.9.26): proxy-mode plans set `route.auto_detect_interface` to false (`SingboxContracts.UnbindProxyMode`); TUN plans keep it.
public static class NaiveDivergence
{
    public static JsonNode? Expected(JsonNode? pythonPlan)
    {
        if (pythonPlan is not JsonObject p || p["singbox_config"] is not JsonObject) return pythonPlan;   // a whole plan or the WARP record
        var plan = (JsonObject)p.DeepClone(); var config = (JsonObject)plan["singbox_config"]!; Ipv6Refusal.Insert(config);
        if (!((config["inbounds"] as JsonArray)?.OfType<JsonObject>().Any(i => i["type"]?.ToString() == "tun") ?? false)) SingboxContracts.UnbindProxyMode(config);   // third divergence (0.9.26): proxy mode does not tie the core's sockets to an interface
        return plan;
    }
}

public static class PythonSocksTlsDivergence
{
    public static bool Recorded(JsonNode? node)
    {
        if (node is JsonObject o) { if ((o["type"]?.ToString() is "socks" or "shadowsocks") && o["tls"] is not null) return true; return o.Any(kv => Recorded(kv.Value)); }
        return node is JsonArray a && a.Any(Recorded);
    }

    /// What the Xray shape must be: the hybrid plan, a `socks` outbound in the Xray sidecar carrying the TLS, and no `tls` field on any sing-box outbound.
    public static string? Problem(JsonObject plan)
    {
        if (plan["outcome"]?.ToString() != "hybrid_xray_sidecar") return "not planned through the Xray sidecar: " + plan["outcome"];
        var outs = plan["xray_sidecar"]?["config"]?["outbounds"] as JsonArray; var socks = outs?.OfType<JsonObject>().FirstOrDefault(x => x["protocol"]?.ToString() == "socks" && x["streamSettings"]?["security"]?.ToString() == "tls");
        if (socks is null) return "the Xray sidecar has no socks outbound with TLS";
        return Recorded(plan["singbox_config"]) ? "a sing-box outbound still carries tls" : null;
    }
}

/// The fourth divergence (1.0.23): the archived planner planned VMess over HTTP/2 and QUIC. Xray 26.12.22 refuses to build them («The feature HTTP/QUIC transport has been removed», asked with `xray run -test` on 2026-12-25) and with one such row the whole pool, so the C# planner says the reason before the start.
public static class RemovedTransportDivergence
{
    public static bool Is(PlanNode node) => node.Core == Kvn.Domain.ProtocolCore.Xray && Kvn.Domain.XraySettings.UnknownTransport(node.Outbound) is "h2" or "h3" or "http" or "quic";
}

/// The fifth (1.0.24): one Trojan node of the corpus has a REALITY key that is not a key. The core ends at it («Failed to build REALITY config»), the planner says so before the start (`XrayRow`, checked against the core in `PublicListTests`).
public static class BrokenRowDivergence
{
    public static bool Is(PlanNode node) => node.Core == Kvn.Domain.ProtocolCore.Xray && Kvn.Domain.XrayRow.Problem(node.Outbound).Length > 0;
}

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
                    "tun" => RuntimePlanner.PlanTun(doc, node, env, src), "proxy" => RuntimePlanner.PlanProxy(doc, node, env, src, shareLan: true),
                    "tun-lan-v6" => RuntimePlanner.PlanTun(doc, node, env, src, shareLan: true, ipv6First: true), "proxy-v6" => RuntimePlanner.PlanProxy(doc, node, env, src, ipv6First: true, shareLan: true),   // the old app always listened on all addresses in proxy mode; ours only when shared (SingboxContracts.ApplyForProxy)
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
            if (BrokenRowDivergence.Is(node)) { if (plan is null && failure!.Contains("записан с ошибкой")) outcomes["broken row"] = outcomes.GetValueOrDefault("broken row") + 1; else problems.Add($"{tag}: a row the core refuses must be refused with the reason: {failure}"); continue; }
            if (RemovedTransportDivergence.Is(node)) { if (plan is null && failure!.Contains("удалён в Xray")) outcomes["removed transport"] = outcomes.GetValueOrDefault("removed transport") + 1; else problems.Add($"{tag}: a transport the core removed must be refused with the reason: {failure}"); continue; }
            if (plan is null) { problems.Add($"{tag}: python plans, c# refuses: {failure}"); continue; }
            if (PythonSocksTlsDivergence.Recorded(rec["plan"])) { if (PythonSocksTlsDivergence.Problem(plan) is { } why) problems.Add($"{tag}: {why}"); else outcomes["xray socks tls"] = outcomes.GetValueOrDefault("xray socks tls") + 1; continue; }
            outcomes[plan["outcome"]!.ToString()] = outcomes.GetValueOrDefault(plan["outcome"]!.ToString()) + 1;
            problems.AddRange(JsonDiff.Paths(NaiveDivergence.Expected(rec["plan"]), plan, tag).Take(6));
            var tcp = rec["alloc"]!["tcp"]!.AsArray().Select(x => (x![0]!.GetValue<int>(), x[1]!.GetValue<int>())).ToList();
            if (!tcp.SequenceEqual(env.TcpCalls)) problems.Add($"{tag}: port allocation calls");
            if (rec["alloc"]!["creds"]!.GetValue<int>() != env.CredentialCount || rec["alloc"]!["udp"]!.GetValue<int>() != env.UdpCount) problems.Add($"{tag}: credential/udp allocation count");
        }
        Assert.True(count > 30, "the plan corpus is missing or too small");
        Assert.True(problems.Count == 0, $"{problems.Count} differences over {count} plans ({string.Join(", ", outcomes.Select(o => o.Key + " " + o.Value))}):\n" + string.Join("\n", problems.Take(30)));
    }

    /// Owner's journal 2026-12-06: in proxy mode every dial of the core failed with WSAEADDRNOTAVAIL because sing-box tied its sockets to the interface it guessed. Proxy mode now leaves the choice to the system's routes; TUN keeps the tie (loop prevention).
    [Fact]
    public void Proxy_mode_does_not_tie_the_cores_sockets_to_an_interface_and_tun_mode_does_on_the_real_template()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!.AsObject(); var env0 = golden["env"]!.AsObject();
        var doc = SingboxContracts.Parse("default.json", File.ReadAllText(Path.Combine(Dir, "template.json"))); Assert.Equal(true, doc.Payload["route"]?["auto_detect_interface"]?.GetValue<bool>());
        var paths = env0["paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString()); var src = env0["template_path"]!.ToString();
        IPlanEnvironment Env() => new DeterministicEnvironment(new SpeedTestPaths(env0["speed_test_xray"]!.ToString(), env0["speed_test_hysteria"]!.ToString(), env0["speed_test_singbox"]!.ToString()), paths);
        int checkedPlans = 0;
        foreach (var rec in golden["records"]!.AsArray().Where(r => r!["error"] is null && r["mode"]!.ToString() is "proxy" or "tun").Take(20))
        {
            var node = PlanNode.From(LinkParser.ParseSingle(rec!["link"]!.ToString()), "x"); bool tun = rec["mode"]!.ToString() == "tun";
            var plan = tun ? RuntimePlanner.PlanTun(doc, node, Env(), src) : RuntimePlanner.PlanProxy(doc, node, Env(), src);
            Assert.Equal(tun, plan["singbox_config"]!["route"]!["auto_detect_interface"]!.GetValue<bool>()); checkedPlans++;
        }
        Assert.True(checkedPlans >= 10);
    }

    [Fact]
    public void The_strict_family_modes_put_the_strategy_on_the_server_name_of_every_real_corpus_plan_and_change_nothing_else_about_the_plan_shape()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!.AsObject(); var env0 = golden["env"]!.AsObject();
        var doc = SingboxContracts.Parse("default.json", File.ReadAllText(Path.Combine(Dir, "template.json")));
        var paths = env0["paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
        int planned = 0, withName = 0;
        foreach (var rec in golden["records"]!.AsArray().Where(r => r!["mode"]!.ToString() == "proxy" && r["error"] is null))
        {
            var node = PlanNode.From(LinkParser.ParseSingle(rec!["link"]!.ToString()), "x"); if (RemovedTransportDivergence.Is(node) || BrokenRowDivergence.Is(node)) continue; var src = env0["template_path"]!.ToString();
            JsonObject Plan(string? strict) => RuntimePlanner.PlanProxy(doc, node, new DeterministicEnvironment(new SpeedTestPaths(env0["speed_test_xray"]!.ToString(), env0["speed_test_hysteria"]!.ToString(), env0["speed_test_singbox"]!.ToString()), paths), src, strictFamily: strict);
            var plain = Plan(null).ToJsonString(); var v4 = Plan("ipv4_only").ToJsonString(); var v6 = Plan("ipv6_only").ToJsonString(); planned++;
            // the shipped template already carries `ipv4_only` for the apps' DNS: what a strict mode adds is the strategy on the SERVER NAME, so the occurrences are counted
            int Count(string text, string word) => System.Text.RegularExpressions.Regex.Matches(text, "\"strategy\":\"" + word + "\"").Count;
            Assert.Equal(0, Count(plain, "ipv6_only")); Assert.DoesNotContain("prefer_ipv6", v4); Assert.DoesNotContain("prefer_ipv6", v6); Assert.Equal(0, Count(v4, "ipv6_only")); Assert.Equal(Count(plain, "ipv4_only"), Count(v6, "ipv4_only"));
            bool named = !System.Net.IPAddress.TryParse(node.Server.Trim('[', ']'), out _) && node.Core != Kvn.Domain.ProtocolCore.Amnezia;
            if (!named) { continue; }
            if (Count(v4, "ipv4_only") > Count(plain, "ipv4_only") && Count(v6, "ipv6_only") > 0) withName++;
        }
        Assert.True(planned > 10, "the plan corpus is missing or too small"); Assert.True(withName > 5, $"only {withName} of {planned} plans of a named server carry the strict strategy");
    }

    [Fact]
    public void Apps_ipv4_only_off_takes_exactly_the_ipv4_only_dns_strategy_out_of_every_real_corpus_plan_and_on_changes_nothing()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!.AsObject(); var env0 = golden["env"]!.AsObject();
        var doc = SingboxContracts.Parse("default.json", File.ReadAllText(Path.Combine(Dir, "template.json")));
        var paths = env0["paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString()); int planned = 0;
        foreach (var rec in golden["records"]!.AsArray().Where(r => r!["error"] is null))
        {
            var node = PlanNode.From(LinkParser.ParseSingle(rec!["link"]!.ToString()), "x"); if (RemovedTransportDivergence.Is(node) || BrokenRowDivergence.Is(node)) continue; var src = env0["template_path"]!.ToString(); bool tun = rec["mode"]!.ToString() == "tun";
            IPlanEnvironment Env() => new DeterministicEnvironment(new SpeedTestPaths(env0["speed_test_xray"]!.ToString(), env0["speed_test_hysteria"]!.ToString(), env0["speed_test_singbox"]!.ToString()), paths);
            JsonObject Plan(bool appsV4) => tun ? RuntimePlanner.PlanTun(doc, node, Env(), src, appsIpv4Only: appsV4) : RuntimePlanner.PlanProxy(doc, node, Env(), src, appsIpv4Only: appsV4);
            var on = Plan(true); var off = Plan(false); planned++;
            var onConfig = (JsonObject)on["singbox_config"]!; var offConfig = (JsonObject)off["singbox_config"]!;
            Assert.Equal("ipv4_only", onConfig["dns"]!["strategy"]!.ToString());          // the shipped template carries it, ON leaves it
            Assert.Null(offConfig["dns"]!["strategy"]);                                    // OFF takes it out
            var expected = (JsonObject)onConfig.DeepClone(); ((JsonObject)expected["dns"]!).Remove("strategy");
            {   // the switch also governs the IPv6 refusal: ON has the rule, OFF has not, nothing else differs
                var rules = expected["route"]!["rules"]!.AsArray(); int at = rules.ToList().FindIndex(Ipv6Refusal.Is), sniff = rules.ToList().FindIndex(r => r!["action"]?.ToString() == "sniff");
                Assert.True(at >= 0, "ON must refuse public IPv6"); Assert.True(at < sniff, "the refusal answers the first packet: a sniff rule before it makes the core accept the connection and break it afterwards");
                foreach (var refusal in rules.Where(Ipv6Refusal.Is).ToList()) rules.Remove(refusal);
            }
            Assert.True(JsonNode.DeepEquals(expected, offConfig), "OFF must change nothing but the DNS strategy and the IPv6 refusal");
        }
        Assert.True(planned > 30, "the plan corpus is missing or too small");
    }
}
