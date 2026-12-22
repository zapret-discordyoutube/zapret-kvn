using Kvn.Cores;
using Kvn.Domain;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The PC side of the live check of «Прокси для локальной сети» with another device of the network (run by hand: KVN_LAN_HOST_SECONDS=300, KVN_LAN_AUTH=1 for the password case): a real session on a real
/// server, the local ports open to the network by the firewall rule the app makes, the address and ports written to KVN_LAN_INFO_FILE. Another machine (CT 201 for win10) then uses the proxy as a TV or a browser would;
/// the PC side proves the traffic came in from that machine (a connection whose source is not this PC).
[Collection("RealCores")]
public class LanShareLiveTests
{
    [RealCoreFact]
    public async Task Host_the_local_proxy_for_another_device_of_the_network()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("KVN_LAN_HOST_SECONDS"), out var seconds) || seconds <= 0) return;
        bool auth = Environment.GetEnvironmentVariable("KVN_LAN_AUTH") == "1"; var info = Environment.GetEnvironmentVariable("KVN_LAN_INFO_FILE") ?? Path.Combine(Path.GetTempPath(), "kvn-lan-info.txt");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-lan-" + Guid.NewGuid().ToString("N")[..8]); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var node = RealData.ImportAll().Where(x => x.source == "vless").Select((x, i) => PlanNode.From(x.node, $"lan-{i}")).First();
        var login = auth ? ("tv" + Guid.NewGuid().ToString("N")[..6], Guid.NewGuid().ToString("N")[..16]) : default((string, string)?);
        var env = new SystemPlanEnvironment(bundle, work) { LocalProxyAuth = login };
        var plan = RuntimePlanner.PlanProxy(doc, node, env, "default.json", shareLan: true); int http = plan["http_port"]!.GetValue<int>(), socks = plan["socks_port"]!.GetValue<int>();
        var core = Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"); Assert.Equal("", LanFirewall.Apply(true, new[] { core }, udp: true));
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 120)); await session.StartAsync(plan, cts.Token);
        try
        {
            var address = LanFirewall.LanAddresses().First();
            File.WriteAllText(info, $"{address} {http} {socks}" + (login is { } l ? $" {l.Item1} {l.Item2}" : ""));
            var until = DateTime.UtcNow.AddSeconds(seconds); var from = new HashSet<string>();
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(2000, cts.Token);
                if (session.ClashApiPort <= 0) continue;
                var text = await ClashApi.ConnectionsTextAsync(session.ClashApiPort, cts.Token); if (text is null) continue;
                using var json = System.Text.Json.JsonDocument.Parse(text);
                if (json.RootElement.TryGetProperty("connections", out var conns) && conns.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var c in conns.EnumerateArray()) if (c.TryGetProperty("metadata", out var m) && m.TryGetProperty("sourceIP", out var ip) && ip.GetString() is { Length: > 0 } s && !s.StartsWith("127.") && s != address) from.Add(s);
                if (File.Exists(info + ".done")) break;
            }
            File.WriteAllText(info + ".seen", string.Join(",", from));
            Assert.True(from.Count > 0, "no other device used the local proxy");
        }
        finally { await session.StopAsync(); LanFirewall.Apply(false, Array.Empty<string>()); try { File.Delete(info); File.Delete(info + ".done"); } catch (IOException) { } }
    }
}
