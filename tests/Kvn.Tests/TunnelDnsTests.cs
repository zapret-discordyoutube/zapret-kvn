using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// Field report 2026-12-03 (user on a NaiveProxy key): in TUN mode the connection "hangs until I reconnect by hand". His journal: the DNS through the server (plain DNS, UDP and TCP on port 53) failed:
/// naive refuses UDP (sing-box `socks5: request rejected, code=7`) and his exit failed TCP/53 tunnels (135 in 22 minutes). DoH through the server was tried and REFUTED on the live key: the exits refuse
/// HTTPS to the public resolvers (1.1.1.1, 8.8.8.8, by address and by name, 0/40 in a real TUN) while plain DNS over TCP/53 answered 40/40. Our nodes intercept plain DNS, so plain DNS through the
/// server stays the design; the naive outbound only declares TCP so UDP is refused at once.
[Collection("RealCores")]
public class TunnelDnsTests
{
    static PlanNode Naive() => PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-dns");
    static List<JsonObject> NodeServers(JsonObject config, string detour) => config["dns"]!["servers"]!.AsArray().OfType<JsonObject>().Where(s => s["detour"]?.ToString() == detour).ToList();

    [RealNaiveSlotFact(needCore: true)]
    public void A_naive_line_refuses_public_IPv6_and_keeps_the_plain_DNS_through_the_server_that_our_nodes_intercept()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-dns-" + Guid.NewGuid().ToString("N")[..8]);
        var template = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; var before = NodeServers(template, "proxy");
        var naive = (JsonObject)RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), Naive(), new SystemPlanEnvironment(bundle, work), "default.json")["singbox_config"]!;
        var rules = naive["route"]!["rules"]!.AsArray(); int v6 = rules.ToList().FindIndex(r => JsonNode.DeepEquals(r, Ipv6Refusal.Rule));
        Assert.True(v6 > 0, "a naive line refuses public IPv6 (its exits cannot carry it)");
        Assert.All(rules.Take(v6).OfType<JsonObject>(), r => Assert.True(r["action"]?.ToString() is "sniff" or "hijack-dns" || Ipv6Refusal.Is(r) || r["process_path"] is not null || r["process_name"] is not null, "only the service rules go before it: naive's own connection to its server stays direct"));
        var after = NodeServers(naive, "proxy");
        Assert.Equal(before.Select(s => s["type"]!.ToString() + " " + s["tag"]), after.Select(s => s["type"]!.ToString() + " " + s["tag"]));   // the node DNS is the template's own, untouched
    }

    [RealNaiveSlotFact(needCore: true)]
    public async Task The_real_core_accepts_the_naive_plan_with_the_IPv6_rule_in_both_modes()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-dns-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var tun in new[] { true, false })
        {
            var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var env = new SystemPlanEnvironment(bundle, work + (tun ? "-t" : "-p"));
            var plan = tun ? RuntimePlanner.PlanTun(doc, Naive(), env, "default.json") : RuntimePlanner.PlanProxy(doc, Naive(), env, "default.json");
            var config = (JsonObject)plan["singbox_config"]!; Assert.Contains(config["route"]!["rules"]!.AsArray(), r => JsonNode.DeepEquals(r, Ipv6Refusal.Rule));
            var (level, message) = await Kvn.Routing.ConfigCheck.CheckTextAsync(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"), config.ToJsonString(), work + "-check");
            Assert.True(level == "success", (tun ? "TUN: " : "proxy: ") + message);
            var off = (JsonObject)(tun ? RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), Naive(), env, "default.json", appsIpv4Only: false) : RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), Naive(), env, "default.json", appsIpv4Only: false))["singbox_config"]!;
            Assert.DoesNotContain(off["route"]!["rules"]!.AsArray(), r => JsonNode.DeepEquals(r, Ipv6Refusal.Rule));   // «IPv4 only for apps» off: nothing is refused
        }
    }

    /// One DNS query (A record) sent as UDP to a public resolver address: inside a TUN the system routes it into the tunnel, where sing-box hijacks it and answers from its own DNS rules. Any answer with our id (an address or
    /// NXDOMAIN) proves the DNS path works; no answer within the timeout is the stall.
    static async Task<(bool Answered, long Ms)> QueryAsync(string name, CancellationToken ct)
    {
        var id = (ushort)Random.Shared.Next(1, 65535); var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
        q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        using var udp = new UdpClient(AddressFamily.InterNetwork); var clock = Stopwatch.StartNew();
        await udp.SendAsync(q.ToArray(), q.Count, new IPEndPoint(IPAddress.Parse("1.0.0.1"), 53));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(6));
        try { while (true) { var r = await udp.ReceiveAsync(limit.Token); if (r.Buffer.Length >= 2 && r.Buffer[0] == (byte)(id >> 8) && r.Buffer[1] == (byte)id) return (true, clock.ElapsedMilliseconds); } }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, clock.ElapsedMilliseconds); }
    }

    static readonly string[] Domains = { "wikipedia.org", "github.com", "stackoverflow.com", "python.org", "mozilla.org", "kernel.org", "debian.org", "rust-lang.org", "nodejs.org", "docker.com" };

    /// A real TUN on the real Naive key with the real template: 40 names nobody asked before (a fresh label in front of real domains, so no cache can answer) are resolved through the tunnel's DNS,
    /// which goes through the server as plain DNS (the UDP half is refused by naive, the TCP half answers). Measured 2026-12-03: 40/40, median 223 ms; DoH through the same server: 0/40.
    [RealTunFact]
    public async Task On_a_naive_line_fresh_names_resolve_through_the_tunnel_over_plain_DNS_on_TCP_53()
    {
        Assert.True(RealNaiveSlotFactAttribute.KeyFiles.Count > 0, "no real NaiveProxy test key on this machine");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-tundns-" + Guid.NewGuid().ToString("N")[..8]); var notes = new List<string>();
        var plan = RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), Naive(), new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(420));
        for (int attempt = 1; ; attempt++)   // a live server: a start its own silence fails is retried
        {
            try { await session.StartAsync(plan, cts.Token); break; }
            catch (SessionException e) when (e.Kind == "TunnelNotReady" && attempt < 3) { notes.Add($"start {attempt} not ready, again"); await Task.Delay(TimeSpan.FromSeconds(10), cts.Token); }
        }
        var times = new List<long>(); int ok = 0;
        try
        {
            await Task.Delay(1500, cts.Token);
            for (int i = 0; i < 40; i++) { var (answered, ms) = await QueryAsync($"kvn{Guid.NewGuid().ToString("N")[..10]}.{Domains[i % Domains.Length]}", cts.Token); if (answered) { ok++; times.Add(ms); } }
        }
        finally { await session.StopAsync(); }
        times.Sort(); notes.Add($"{ok}/40 answered, median {(times.Count > 0 ? times[times.Count / 2] : -1)} ms");
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "tunnel DNS on naive (plain): " + string.Join(" | ", notes) + Environment.NewLine);
        Assert.True(ok >= 36, "fresh names must resolve through the naive server's DNS: " + string.Join(" | ", notes));
    }
}
