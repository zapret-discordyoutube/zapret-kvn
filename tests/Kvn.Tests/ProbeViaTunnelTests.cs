using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Another server checked from INSIDE the live tunnel (the temporary core dials it through the tunnel's loopback HTTP proxy), so the provider sees the tunnel and never a connection to the server being checked.
/// Proven on the real subscription's own nodes and the real cores: the generated configs are accepted by `xray run -test` and `sing-box check`, and a real second server answers through a real first tunnel.
[Collection("RealCores")]
public class ProbeViaTunnelTests
{
    static PlanNode Real(string source, int skip = 0) { var all = RealData.ImportAll().Where(x => x.source == source).Skip(skip).First(); return PlanNode.From(all.node, $"real-{source}-{skip}"); }

    static (int Code, string Output) Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(exe)! })!;
        var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd(); p.WaitForExit(20000); return (p.ExitCode, text);
    }

    [RealCoreFact]
    public void The_chained_config_of_a_real_Xray_node_is_accepted_by_the_real_core_and_dials_through_the_tunnel_proxy()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var node = Real("vless");
        var config = LatencyProbe.XrayConfig(node, 18999, node.Server, new[] { node.Server }, false, viaPort: 17777);
        var outs = (JsonArray)config["outbounds"]!; Assert.Equal("http", outs.OfType<JsonObject>().First(o => o["tag"]?.ToString() == "via-tunnel")["protocol"]!.ToString());
        Assert.Equal("via-tunnel", outs.OfType<JsonObject>().First(o => o["tag"]?.ToString() == "proxy")["streamSettings"]!["sockopt"]!["dialerProxy"]!.ToString());
        var file = Path.Combine(Path.GetTempPath(), "via-" + Guid.NewGuid().ToString("N")[..8] + ".json"); File.WriteAllText(file, config.ToJsonString());
        try { var (code, text) = Run(bundle.Xray, $"run -test -c \"{file}\""); Assert.True(code == 0, "the real Xray refused the chained probe config: " + text[..Math.Min(400, text.Length)]); } finally { File.Delete(file); }
    }

    [RealCoreFact]
    public void The_chained_config_of_a_real_sing_box_node_is_accepted_by_the_real_core()
    {
        // The real subscription holds no node that sing-box carries, so the SHAPE is checked on the link corpus (real link formats of Shadowsocks, SOCKS, HTTP): the real core's `check` accepts or refuses the config; nothing is dialed.
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!["records"]!.AsArray();
        var links = golden.Where(r => r!["mode"]!.ToString() == "proxy" && r["scheme"]!.ToString() is "ss" or "http" or "socks" && r["error"] is null).Select(r => r!["link"]!.ToString()).Distinct().Take(4).ToList(); Assert.NotEmpty(links);
        foreach (var link in links)
        {
            var node = PlanNode.From(LinkParser.ParseSingle(link), "corpus-singbox"); if (node.Core != ProtocolCore.SingBox) continue; var config = LatencyProbe.SingboxConfig(node, 18998, node.Server, new[] { node.Server }, false, viaPort: 17777);
            Assert.Equal("via-tunnel", ((JsonObject)((JsonArray)config["outbounds"]!)[0]!)["detour"]!.ToString());
            var file = Path.Combine(Path.GetTempPath(), "via-" + Guid.NewGuid().ToString("N")[..8] + ".json"); File.WriteAllText(file, config.ToJsonString());
            try { var (code, text) = Run(bundle.SingBox, $"check -c \"{file}\""); Assert.True(code == 0, node.Scheme + ": the real sing-box refused the chained probe config: " + text[..Math.Min(400, text.Length)]); } finally { File.Delete(file); }
        }
    }
    [RealCoreFact]
    public void A_hysteria_server_is_checked_through_the_tunnel_only_with_a_relay_and_says_why_otherwise()
    {
        var node = Real("hysteria2"); Assert.Contains("UDP", LatencyProbe.ViaTunnelReason(node)); Assert.Equal("", LatencyProbe.ViaTunnelReason(node, relay: true));
        var real = Real("vless"); Assert.Equal("", LatencyProbe.ViaTunnelReason(real));
    }

    /// The first real server carries the live tunnel; the second real server is checked through it. The chain is PROVEN to be used by the control: the same probe pointed at a port where no tunnel listens must not answer (a direct dial would have).
    [RealCoreFact]
    public async Task A_second_real_server_answers_through_a_real_live_tunnel_and_not_through_a_dead_port()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-via-" + Guid.NewGuid().ToString("N")[..8]);
        var probe = new LatencyProbe(bundle, Path.Combine(work, "speedtest"), new BootstrapDns());
        // two real lines that answer on their own right now (a dead one proves nothing about the chain)
        var alive = new List<(PlanNode Node, ProbeResult Direct)>();
        foreach (var x in RealData.ImportAll().Where(x => x.source == "vless").Select((x, i) => PlanNode.From(x.node, $"real-vless-{i}")).GroupBy(n => n.Server + n.Port).Select(g => g.First()).Take(8))
        {
            var r = await probe.ProbeNodeAsync(x); if (r.State == ProbeResult.Ok) alive.Add((x, r)); if (alive.Count == 2) break;
        }
        Assert.True(alive.Count == 2, $"UNPROVEN: only {alive.Count} real VLESS lines answer directly right now");
        var active = alive[0].Node; var other = alive[1].Node; var direct = alive[1].Direct;
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), active, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns());
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await session.StartAsync(plan, cts.Token);
            var via = await probe.ProbeNodeAsync(other, viaPort: session.HttpPort);
            Assert.True(via.State == ProbeResult.Ok, $"{via.State}: {via.Reason}"); Assert.True(via.ViaTunnel); Assert.True(via.PingMs > 0);
            // The second number (owner 2026-12-06): the active line's own trip to the same target, taken in the same round, is the same kind of number as the active line's ping.
            Assert.True(via.LegMs > 0, "the active line's trip was not measured");
            // the active line's ping as the table shows it, three times a moment later: one sample of a live server swings by a factor of two from second to second (2026-12-21 gate: leg 815 / ping 367, then leg 609 / ping 878 on the next run), so the leg is held against the range of three
            var selves = new List<int>(); for (int k = 0; k < 3; k++) selves.Add(await LatencyProbe.WarmRttAsync(session.HttpPort)); int self = selves.OrderBy(v => v).ElementAt(1), lo = selves.Min(), hi = selves.Max();
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"probe via tunnel: {via.PingMs} ms, leg {via.LegMs} ms (active ping {string.Join("/", selves)} ms), directly {direct.PingMs} ms{Environment.NewLine}");
            Assert.True(via.LegMs!.Value >= lo / 2 - 60 && via.LegMs.Value <= hi * 3 / 2 + 60, $"leg {via.LegMs} ms is not the active line's trip (its pings {string.Join("/", selves)} ms)");
            int dead; { var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); dead = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
            var control = await probe.ProbeNodeAsync(other, viaPort: dead);
            Assert.Equal(ProbeResult.Unmeasured, control.State); Assert.True(control.ViaTunnel); Assert.Contains("через туннель", control.Reason);   // never «dead»: the server may only be unreachable from the tunnel
        }
        finally { await session.StopAsync(); }
    }
}
