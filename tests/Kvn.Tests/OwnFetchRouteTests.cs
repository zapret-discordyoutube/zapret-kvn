using System.Text.Json.Nodes;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-03: subscriptions load THROUGH THE VPN first, then direct («it's better this way, safer»). The fetch reaches the core on a local proxy inbound, where the template's own rules would send a Russian host straight out,
/// so `OwnFetchRoute` pins the subscription hosts on those inbounds to the VPN; traffic through TUN keeps the person's rules.
public class OwnFetchRouteTests
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "corpus");

    [Fact]
    public void On_every_recorded_plan_the_subscription_hosts_go_to_the_vpn_before_any_rule_of_the_template()
    {
        // the real plans the planner made from the real template (plans.golden.json): the rule must come before the template's «Russia directly» rule, cover exactly the local proxy inbounds and never TUN
        var records = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!["records"]!.AsArray(); int checkedPlans = 0;
        foreach (var rec in records)
        {
            if (rec!["plan"] is not JsonObject plan || plan["singbox_config"] is not JsonObject) continue;
            var copy = (JsonObject)plan.DeepClone(); OwnFetchRoute.Apply(copy, new[] { "URL.Example-Sub.ru", "203.0.113.5" });
            var config = (JsonObject)copy["singbox_config"]!; var rules = config["route"]!["rules"]!.AsArray();
            int pinned = rules.Select((r, i) => (r, i)).Single(x => x.r is JsonObject o && o["domain"] is JsonArray d && d.Any(v => v!.ToString() == "url.example-sub.ru")).i;
            var rule = (JsonObject)rules[pinned]!; Assert.Equal("proxy", rule["outbound"]!.ToString()); Assert.Equal("203.0.113.5/32", rule["ip_cidr"]![0]!.ToString());
            var inbounds = rule["inbound"]!.AsArray().Select(t => t!.ToString()).ToHashSet(); Assert.DoesNotContain("tun-in", inbounds); Assert.Contains("http-in", inbounds);
            Assert.True(inbounds.SetEquals(config["inbounds"]!.AsArray().OfType<JsonObject>().Where(i => i["type"]!.ToString() is "socks" or "http" or "mixed").Select(i => i["tag"]!.ToString())));
            int ru = rules.Select((r, i) => (r, i)).FirstOrDefault(x => x.r is JsonObject o && o["outbound"]?.ToString() == "direct" && o["rule_set"] is JsonArray rs && rs.Any(v => v!.ToString() == "geoip-ru")).i;
            if (ru > 0) Assert.True(pinned < ru, "the pin must come before «Russia directly»");
            var again = (JsonObject)copy.DeepClone(); OwnFetchRoute.Apply(again, new[] { "url.example-sub.ru", "203.0.113.5" }); Assert.Equal(rules.Count, again["singbox_config"]!["route"]!["rules"]!.AsArray().Count);   // idempotent
            checkedPlans++;
        }
        Assert.True(checkedPlans >= 50, $"only {checkedPlans} plans"); 
        var untouched = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plans.golden.json")))!["records"]![0]!["plan"]!.AsObject(); var before = untouched.ToJsonString(); OwnFetchRoute.Apply(untouched, Array.Empty<string>()); Assert.Equal(before, untouched.ToJsonString());
    }

    [Fact]
    public async Task With_the_vpn_up_the_fetch_starts_through_the_vpn()
    {
        // nothing listens on either side: only the ORDER of the routes is the fact under test (the first route started is the VPN's)
        var http = new SubscriptionHttp("0.9.14"); var order = new List<bool>(); int closed = FreePort();
        await Assert.ThrowsAnyAsync<Exception>(() => http.FetchAsync(new SubscriptionRequest("https://127.0.0.1:" + FreePort() + "/sub"), FetchMode.Auto, closed, TimeSpan.FromSeconds(4), via => { lock (order) order.Add(via); }));
        Assert.True(order.Count >= 1); Assert.True(order[0], "the first route must be the VPN");
        var direct = new List<bool>(); await Assert.ThrowsAnyAsync<Exception>(() => http.FetchAsync(new SubscriptionRequest("https://127.0.0.1:" + FreePort() + "/sub"), FetchMode.Auto, 0, TimeSpan.FromSeconds(3), via => { lock (direct) direct.Add(via); }));
        Assert.All(direct, v => Assert.False(v));   // no VPN: direct only
    }

    [Fact]
    public async Task A_refresh_asked_for_one_route_starts_that_route_and_no_other()
    {
        // the menu's «только через VPN» / «только напрямую» (owner via vpnbot 2026-12-11); as above, only WHICH routes start is the fact under test
        var http = new SubscriptionHttp("0.9.36"); int closed = FreePort();
        var vpn = new List<bool>(); await Assert.ThrowsAnyAsync<Exception>(() => http.FetchAsync(new SubscriptionRequest("https://127.0.0.1:" + FreePort() + "/sub"), FetchMode.Proxy, closed, TimeSpan.FromSeconds(3), via => { lock (vpn) vpn.Add(via); }));
        Assert.NotEmpty(vpn); Assert.All(vpn, v => Assert.True(v));
        var direct = new List<bool>(); await Assert.ThrowsAnyAsync<Exception>(() => http.FetchAsync(new SubscriptionRequest("https://127.0.0.1:" + FreePort() + "/sub"), FetchMode.Direct, closed, TimeSpan.FromSeconds(3), via => { lock (direct) direct.Add(via); }));
        Assert.NotEmpty(direct); Assert.All(direct, v => Assert.False(v));   // the tunnel is up, but the person asked for direct
        var none = new List<bool>(); await Assert.ThrowsAsync<SubscriptionFetchException>(() => http.FetchAsync(new SubscriptionRequest("https://127.0.0.1:" + FreePort() + "/sub"), FetchMode.Proxy, 0, TimeSpan.FromSeconds(3), via => { lock (none) none.Add(via); }));
        Assert.Empty(none);   // through the VPN with no VPN: refused, nothing fetched directly instead
    }

    static int FreePort() { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); int p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
}
