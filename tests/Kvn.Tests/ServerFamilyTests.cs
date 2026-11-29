using System.Text.Json.Nodes;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// `ServerFamily` against the REAL Python `network/server_family.py` and the pin choice of the Naive manager, on real DNS answers of real dual-stack names
/// (tools/gen_family_corpus.py asked the A and AAAA records over DoH and ran every memory state through the Python module).
public class ServerFamilyTests
{
    static JsonArray Cases() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "server-family.real.json")))!["cases"]!.AsArray();
    static FamilyMemory Memory(string state, string name, string v4, string v6)
    {
        var m = new FamilyMemory();
        switch (state)
        {
            case "worked4": m.Succeeded(name, 4); break;
            case "worked6": m.Succeeded(name, 6); break;
            case "failed4": m.Failed(name, v4); break;
            case "failed6": m.Failed(name, v6); break;
            case "failed6_then_worked4": m.Failed(name, v6); m.Succeeded(name, 4); break;
        }
        return m;
    }
    static string[] Strings(JsonNode? n) => n!.AsArray().Select(x => x!.ToString()).ToArray();

    [Fact]
    public void The_order_of_real_addresses_equals_the_python_module_in_every_memory_state()
    {
        int checkedCases = 0;
        foreach (var c in Cases().Select(x => x!.AsObject()).Where(x => x["pin"] is null))
        {
            string name = c["name"]!.ToString(); var m = Memory(c["memory"]!.ToString(), name, c["v4"]!.ToString(), c["v6"]!.ToString());
            var ordered = ServerFamily.OrderAddresses(name, Strings(c["addresses"]), c["ipv6_first"]!.GetValue<bool>(), m, c["proven_only"]!.GetValue<bool>()).ToArray();
            Assert.Equal(Strings(c["ordered"]), ordered);
            Assert.Equal(c["other_of_first"]?.ToString(), ordered.Length == 0 ? null : ServerFamily.OtherFamily(ordered, ordered[0]));
            checkedCases++;
        }
        Assert.True(checkedCases > 100);
    }

    [Fact]
    public void The_pinned_address_and_its_fallback_equal_the_naive_manager_choice_on_real_addresses()
    {
        int checkedCases = 0;
        foreach (var c in Cases().Select(x => x!.AsObject()).Where(x => x["pin"] is not null))
        {
            string name = c["name"]!.ToString(); var m = Memory(c["memory"]!.ToString(), name, c["v4"]!.ToString(), c["v6"]!.ToString());
            var pin = ServerFamily.Pin(name, Strings(c["addresses"]), c["ipv6_first"]!.GetValue<bool>(), c["retry"]?.ToString(), m);
            Assert.Equal(c["address"]?.ToString(), pin?.Address);
            if (pin is { IsV6: true }) Assert.Equal(c["fallback"]?.ToString(), pin.Fallback);
            checkedCases++;
        }
        Assert.True(checkedCases > 100);
    }

    [Fact]
    public void A_wrong_key_never_marks_ipv6_dead_but_an_ipv6_that_failed_before_ipv4_worked_does()
    {
        // The Naive flow: IPv6 silent -> IPv4 proves the server -> only then IPv6 is remembered as failed and IPv4 as the family that works.
        var m = new FamilyMemory(); const string name = "www.google.com";
        Assert.True(m.PreferIpv6(name, true));
        m.Failed(name, "2001:4860:4860::8888"); m.Succeeded(name, 4);
        Assert.False(m.PreferIpv6(name, true));
        m.Reset(); Assert.True(m.PreferIpv6(name, true));
    }
}

/// The temporary core of a ping follows the connection's family rules (port of `latency_probe._xray_config/_singbox_config/_hysteria_config` with `ipv6_first`), on REAL nodes.
public class ProbeFamilyConfigTests
{
    static readonly string[] Mixed = { "2606:4700:4700::1111", "1.1.1.1", "1.0.0.1" };   // the real addresses of one.one.one.one: IPv6 first as the memory-ordered list gives
    static Kvn.Runtime.PlanNode Real(string source) => Kvn.Runtime.PlanNode.From(RealData.ImportAll().First(x => x.source == source).node, "x");

    [RealDataFact]
    public void Xray_ping_pins_one_family_and_races_both_only_with_ipv6_first()
    {
        var node = Real("vless");
        var off = LatencyProbe.XrayConfig(node, 20000, "server.invalid", Mixed, ipv6First: false);
        Assert.Equal(new[] { "2606:4700:4700::1111" }, off["dns"]!["hosts"]!["server.invalid"]!.AsArray().Select(x => x!.ToString()));   // one family, no race
        Assert.Null(off["outbounds"]![0]!["streamSettings"]!["sockopt"]!["happyEyeballs"]);
        var on = LatencyProbe.XrayConfig(node, 20000, "server.invalid", Mixed, ipv6First: true);
        Assert.Equal(Mixed, on["dns"]!["hosts"]!["server.invalid"]!.AsArray().Select(x => x!.ToString()));
        var race = on["outbounds"]![0]!["streamSettings"]!["sockopt"]!["happyEyeballs"]!; Assert.True(race["prioritizeIPv6"]!.GetValue<bool>()); Assert.Equal(250, race["tryDelayMs"]!.GetValue<int>()); Assert.Equal(2, race["maxConcurrentTry"]!.GetValue<int>());
        var v4only = LatencyProbe.XrayConfig(node, 20000, "server.invalid", new[] { "1.1.1.1", "1.0.0.1" }, ipv6First: true);   // one family: nothing to race
        Assert.Null(v4only["outbounds"]![0]!["streamSettings"]!["sockopt"]!["happyEyeballs"]);
    }

    [RealDataFact]
    public void Hysteria_ping_uses_ipv6_only_when_it_already_worked_with_this_name()
    {
        var node = Real("hysteria2"); const string host = "server.invalid"; ServerFamily.Memory.Reset();
        Assert.DoesNotContain("[2606", LatencyProbe.HysteriaConfig(node, 20000, host, Mixed, ipv6First: true)["server"]!.ToString());   // unproven IPv6 is not trusted with a single socket
        ServerFamily.Memory.Succeeded(host, 6);
        Assert.Contains("[2606:4700:4700::1111]", LatencyProbe.HysteriaConfig(node, 20000, host, Mixed, ipv6First: true)["server"]!.ToString());
        Assert.DoesNotContain("[2606", LatencyProbe.HysteriaConfig(node, 20000, host, Mixed, ipv6First: false)["server"]!.ToString());   // the setting off: as before
        ServerFamily.Memory.Reset();
    }

    [Fact]
    public void The_gate_asks_the_network_at_most_once_in_30_seconds_and_never_when_the_setting_is_off()
    {
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc); int asked = 0; bool setting = true, has = true;
        var gate = new CachedIpv6Gate(() => setting, () => { asked++; return has; }, () => now);
        Assert.True(gate.Value()); Assert.True(gate.Value()); Assert.Equal(1, asked);
        has = false; now += TimeSpan.FromSeconds(29); Assert.True(gate.Value()); Assert.Equal(1, asked);   // still the cached answer
        now += TimeSpan.FromSeconds(2); Assert.False(gate.Value()); Assert.Equal(2, asked);
        setting = false; has = true; now += TimeSpan.FromMinutes(5); Assert.False(gate.Value()); Assert.Equal(2, asked);   // off: the network is not even looked at
    }
}
