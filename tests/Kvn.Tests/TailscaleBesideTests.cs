using System.Text.Json.Nodes;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The ordinary Tailscale beside this program (2026-12-24). The rules of Windows below are the ones Tailscale 1.106.6 wrote on win10 (its reverse zones shortened); the plans are the recorded ones of the real template.
public class TailscaleBesideTests
{
    static readonly PrivateNames.Rule[] OfTailscale =
    {
        new(new[] { ".0.e.1.a.c.5.1.1.a.7.d.f.ip6.arpa", ".100.100.in-addr.arpa", ".84.100.in-addr.arpa" }, "100.100.100.100;fd7a:115c:a1e0::53"),
        new(new[] { ".85.100.in-addr.arpa", ".99.100.in-addr.arpa", ".home.arpa", ".home.test" }, "100.100.100.100;fd7a:115c:a1e0::53"),
    };

    [Fact]
    public void The_domains_of_the_private_network_are_left_out_of_the_proxy()
    {
        var names = PrivateNames.Domains(OfTailscale); Assert.Equal(new[] { "home.test" }, names);
        var bypass = PrivateNames.ProxyBypass(names).Split(';');
        foreach (var part in ProxyPlan.Bypass.Split(';').Concat(new[] { "100.64.*", "100.100.*", "100.127.*", "*.ts.net", "*.home.arpa", "*.home.test", "home.test" })) Assert.Contains(part, bypass);
        Assert.DoesNotContain("100.63.*", bypass); Assert.DoesNotContain("100.128.*", bypass); Assert.Equal("<local>", bypass[^1]);
        var env = PrivateNames.NoProxy(names).Split(','); foreach (var part in EnvProxyPlan.NoProxy.Split(',').Concat(new[] { "100.64.0.0/10", ".ts.net", ".home.arpa", ".home.test" })) Assert.Contains(part, env);
    }

    [Fact]
    public void A_site_opened_by_a_public_DNS_service_stays_in_the_VPN()
    {
        Assert.Empty(PrivateNames.Domains(new PrivateNames.Rule[] { new(new[] { ".chatgpt.com" }, "83.220.169.155"), new(new[] { ".openai.com" }, "127.0.0.1"), new(new[] { ".example.com" }, "10.0.0.1;8.8.8.8"), new(new[] { "." }, "100.100.100.100"), new(new[] { ".example.org" }, "") }));
        Assert.Equal(new[] { "corp.example" }, PrivateNames.Domains(new PrivateNames.Rule[] { new(new[] { ".corp.example", "bad name;x" }, "10.20.0.1, 192.168.4.4") }));
    }

    [Fact]
    public void In_every_recorded_plan_only_the_UDP_of_Tailscale_goes_past_the_VPN_and_its_names_stay_with_the_tunnel()
    {
        var records = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!["records"]!.AsArray(); int withTun = 0;
        foreach (var rec in records)
        {
            if (rec!["plan"]?["singbox_config"] is not JsonObject recorded) continue;
            var config = (JsonObject)recorded.DeepClone(); bool tun = config["inbounds"]!.AsArray().Any(i => i!["type"]!.ToString() == "tun");
            Assert.Equal(tun, TailscaleBeside.Apply(config)); if (!tun) { Assert.Equal(recorded.ToJsonString(), config.ToJsonString()); continue; }
            var rules = config["route"]!["rules"]!.AsArray(); int at = rules.ToList().FindIndex(r => r!["process_name"] is JsonArray n && n.Any(x => x!.ToString() == "tailscaled.exe"));
            Assert.Equal("udp", rules[at]!["network"]!.ToString()); Assert.Equal("direct", config["outbounds"]!.AsArray().Single(o => o!["tag"]!.ToString() == rules[at]!["outbound"]!.ToString())!["type"]!.ToString());
            Assert.All(rules.Skip(at), r => Assert.False(r!["action"]?.ToString() is "sniff" or "hijack-dns"));
            Assert.False(TailscaleBeside.Apply(config)); withTun++;
        }
        Assert.True(withTun >= 20, $"only {withTun} plans with a TUN");
    }
}
