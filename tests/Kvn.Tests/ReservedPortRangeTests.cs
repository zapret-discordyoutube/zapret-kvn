using System.Text.Json.Nodes;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// A tester's PC 2026-12-02 (sing-box «clash external controller listen 127.0.0.1:19180: bind: Only one usage of each socket address»): with 19080..19179 unusable (a Windows/Hyper-V reserved block, `netsh int ipv4 show excludedportrange protocol=tcp`)
/// the Clash API and the Xray sidecar API both took the first usable port, 19180. Real nodes of the test person, the real planner and the real template; the reserved list is the tester's own (Hyper-V moves these blocks at a reboot).
public class ReservedPortRangeTests
{
    /// The environment of the golden run, with a block of ports that no «is it free» test can pass, as a reserved range behaves.
    /// `netsh int ipv4 show excludedportrange protocol=tcp` on the tester's PC (administered 50000-50059 included).
    static readonly (int From, int To)[] TestersReserved = { (5357, 5357), (18080, 18179), (18280, 19179), (19213, 19312), (19470, 19569), (19670, 20669), (23163, 23362), (50000, 50059) };
    static bool Reserved(int port) => TestersReserved.Any(r => port >= r.From && port <= r.To);

    sealed class ReservedRange(DeterministicEnvironment inner) : IPlanEnvironment
    {
        public int FindFreePort(int preferred, IEnumerable<int>? portRange = null, ISet<int>? excluded = null, bool allowEphemeralFallback = false)
            => inner.FindFreePort(preferred, portRange, new HashSet<int>((excluded ?? new HashSet<int>()).Concat(TestersReserved.SelectMany(r => Enumerable.Range(r.From, r.To - r.From + 1)))), allowEphemeralFallback);
        public bool IsLocalPortFree(string listen, int port) => !Reserved(port) && inner.IsLocalPortFree(listen, port);
        public int FreeUdpPort() => inner.FreeUdpPort();
        public (string User, string Password) LoopbackCredentials(string prefix, int passwordLength) => inner.LoopbackCredentials(prefix, passwordLength);
        public string NextTunInterfaceName() => inner.NextTunInterfaceName();
        public SpeedTestPaths SpeedTest => inner.SpeedTest;
        public (int Socks, int Http) RequestedProxyPorts => inner.RequestedProxyPorts;
        public string Path(string constantName) => inner.Path(constantName);
        public IReadOnlyList<string> CachedAddresses(string host) => inner.CachedAddresses(host);
    }

    static void Collect(JsonNode? node, List<(string Key, int Port)> found)
    {
        switch (node)
        {
            case JsonObject o: foreach (var (k, v) in o) { if (k is "socks_port" or "http_port" or "relay_port" or "protect_port" or "api_port" or "dns_port" && v is JsonValue jv && jv.TryGetValue<int>(out var n)) found.Add((k, n)); Collect(v, found); } break;
            case JsonArray a: foreach (var i in a) Collect(i, found); break;
        }
    }

    [RealDataFact]
    public void With_a_reserved_block_of_ports_no_two_roles_of_a_real_plan_share_a_port()
    {
        var contracts = JsonNode.Parse(RealData.Text("contracts.json"))!.AsObject(); var env0 = contracts["env"]!.AsObject(); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var paths = env0["paths"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.ToString()); var speed = new SpeedTestPaths(env0["speed_test_xray"]!.ToString(), env0["speed_test_hysteria"]!.ToString(), env0["speed_test_singbox"]!.ToString());
        var imported = RealData.ImportAll(); int planned = 0;
        foreach (var source in new[] { "vless", "hysteria2", "awg" })
        {
            int index = imported.FindIndex(x => x.source == source); if (index < 0) continue; var node = PlanNode.From(imported[index].node, $"real-{index}");
            var plan = RuntimePlanner.PlanProxy(doc, node, new ReservedRange(new DeterministicEnvironment(speed, paths)), env0["template_path"]!.ToString());
            var controller = ((JsonObject)((JsonObject)((JsonObject)plan["singbox_config"]!)["experimental"]!)["clash_api"]!)["external_controller"]!.ToString(); int clash = int.Parse(controller[(controller.LastIndexOf(':') + 1)..]);
            var found = new List<(string Key, int Port)>(); Collect(plan, found); found.Add(("clash", clash));
            Assert.DoesNotContain(found, f => Reserved(f.Port) && f.Key is not ("socks_port" or "http_port"));   // nothing was planned inside a reserved block (the proxy ports are the person\'s own choice and keep their numbers)
            var dupes = found.GroupBy(f => f.Port).Where(g => g.Select(x => x.Key).Distinct().Count() > 1).Select(g => $"{g.Key}: {string.Join("+", g.Select(x => x.Key).Distinct())}").ToList();
            Assert.True(dupes.Count == 0, $"{source}: two roles planned on one port: " + string.Join(", ", dupes)); planned++;
        }
        Assert.True(planned > 0, "no real node was planned");
    }
}
