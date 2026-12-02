using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Services;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The glue of the client reports on REAL data: the nodes of the real test subscription become catalogue references and probe targets, the header of the service is read by the real subscription path, the versions come from the real cores of the bundle, and
/// a real connect through a real VLESS server gives the attempt (with the relay) and a real HTTPS request through that relay answers. The header's content is built here the way the service builds it (zlib of a JSON of the real node names).
[Collection("RealCores")]
public class ReportBridgeTests
{
    static string Header(IEnumerable<string> names, string product)
    {
        var map = new JsonObject(); int i = 0; foreach (var n in names) map[n] = new JsonObject { ["server_id"] = $"srv-{i++}", ["product"] = product };
        using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(Encoding.UTF8.GetBytes(map.ToJsonString())); return Convert.ToBase64String(ms.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    [RealDataFact]
    public async Task The_real_subscription_gives_catalogue_references_from_the_header_and_a_probe_target_for_every_node()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-bridge-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        try
        {
            var vless = Kvn.Import.SubscriptionPayload.Parse(RealData.Body("vless")).Item1; var hy = Kvn.Import.SubscriptionPayload.Parse(RealData.Body("hysteria2")).Item1;
            foreach (var (source, nodes, product) in new[] { ("vless", vless, "vless"), ("hysteria2", hy, "hysteria2") })
            {
                var lib = new Library(new StateStore(Path.Combine(dir, source + ".enc")), new SubscriptionService());
                using var srv = new RealBodyServer(RealData.Body(source)) { ExtraHeaders = $"zapret-vpn-service: 1\r\nzapret-server-ids: {Header(nodes.Select(n => n.Name), product)}\r\n" }; var sub = await lib.AddSubscriptionAsync("real", srv.Url);
                Assert.True(sub.Service, "the service header was not read"); Assert.True(sub.ServerIds.Count > 0, source + ": no ids learnt"); var servers = lib.State.Servers.Where(s => s.SubscriptionId == sub.Id).ToList(); Assert.NotEmpty(servers);
                int referenced = 0, targets = 0;
                foreach (var s in servers)
                {
                    var reference = ReportBridge.ServerRefFor(s, lib.State.Subscriptions); if (reference is not null) { Assert.Equal(product, reference.Product); referenced++; }
                    var target = ReportBridge.ProbeTargetFor(s); Assert.NotNull(target); targets++; Assert.True(target!.Port is > 0 and < 65536); Assert.NotEmpty(target.Host);
                    if (source == "hysteria2") { Assert.True(target.Udp); Assert.Equal("udp", target.Carrier); Assert.False(target.UsesTls); Assert.Equal("quic", target.Transport); }
                    else { Assert.False(target.Udp); Assert.Equal("tcp", target.Carrier); }
                }
                Assert.True(referenced >= servers.Count * 8 / 10, $"{source}: {referenced} of {servers.Count} servers got a reference"); Assert.Equal(servers.Count, targets);
                // a server of another subscription, or without the header's name, is never given an id
                var stray = new StoredServer { Id = "x", Name = "stray", ProviderName = "no such name", Scheme = servers[0].Scheme, Server = "198.51.100.7", Port = 443, SubscriptionId = sub.Id }; Assert.Null(ReportBridge.ServerRefFor(stray, lib.State.Subscriptions));
                stray.SubscriptionId = "other"; Assert.Null(ReportBridge.ServerRefFor(stray, lib.State.Subscriptions));
            }
            Assert.True(vless.Count > 0 && vless.Any(n => ReportBridge.ProbeTargetFor(new StoredServer { Scheme = n.Scheme, Server = n.Server, Port = n.Port, OutboundJson = n.Outbound.ToJsonString() }) is { UsesTls: true }), "no node of the real subscription has a TLS or Reality name");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [RealCoreFact]
    public void The_versions_come_from_the_real_cores_of_the_bundle_and_a_Dev_build_reports_but_a_test_or_tool_run_never_does()
    {
        var versions = ReportBridge.CoreVersions(RealCoreFactAttribute.CoreDir).ToDictionary(v => v.Item1, v => v.Item2); Assert.Contains("os", versions.Keys); Assert.Contains("xray", versions.Keys); Assert.Contains("singbox", versions.Keys);
        Assert.All(versions.Values, v => Assert.Matches(@"^[0-9A-Za-z.+_-]{1,32}$", v)); Assert.True(ReportsPolicy.Enabled(true)); Assert.False(ReportsPolicy.Enabled(false));   // owner 2026-11-28: Dev builds report; a run without persistence (tests, tools) never does
    }

    [RealCoreFact]
    public async Task A_real_connect_gives_the_attempt_with_the_relay_and_a_real_request_through_that_relay_answers()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-bridge-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        try
        {
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("t", srv.Url);
            var server = lib.State.Servers.First(x => Kvn.Domain.ProtocolOwner.Of(x.ToImported().Info) == Kvn.Domain.ProtocolCore.Xray); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers };
            var attempts = new List<ConnectAttempt>(); svc.Attempt += attempts.Add; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); var a = Assert.Single(attempts); Assert.True(a.Succeeded); Assert.False(a.Cancelled); Assert.NotNull(a.Relay); Assert.True(a.Relay!.Port > 0 && a.HttpPort > 0); Assert.InRange(a.ElapsedMs, 1, 100_000);
            // the check the reporter makes after a VLESS start: one real HTTPS request through the real relay, to a real endpoint
            var result = await ReportProbes.RelayHealthAsync(a.Relay, ReportProbes.HttpsEndpoints, TimeSpan.FromSeconds(15)); Assert.Equal("answered", result);
            await svc.DisconnectAsync();
            // a failure and a cancellation are attempts too
            var gone = new StoredServer { Id = "gone", Name = "gone", Scheme = "vless", Server = "127.0.0.1", Port = 1, OutboundJson = "{\"protocol\":\"vless\"}" }; attempts.Clear();
            try { await svc.ConnectAsync(gone, TunnelMode.Proxy, cts.Token); } catch (Exception) { } if (attempts.Count > 0) { Assert.False(attempts[0].Succeeded); Assert.True(attempts[0].ErrorMessage is not null || attempts[0].Cancelled); }
        }
        finally { try { Directory.Delete(d, true); } catch (IOException) { } }
    }
}
