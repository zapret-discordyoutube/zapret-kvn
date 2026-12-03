using System.Diagnostics;
using Kvn.Cores;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Android's finding (2026-12-02): a fixed cost of about 80 KB per server because sing-box builds one Xray instance per VLESS/VMess/Trojan outbound. Does the Windows connection pay the same? A REAL session in proxy mode is started
/// twice on the real subscription, once with a pool of one server and once with every real server in the pool; the private bytes of sing-box.exe and xray.exe of THAT session are read after the connect has settled. The test measures
/// and writes the numbers to the timings log; it only fails when a core does not start or the cost per server is absurd (more than 1 MB per server), so it is a measurement, not a guess.
[Collection("RealCores")]
public class RealMemoryTests
{
    static long PrivateBytes(string dir, string name) => Process.GetProcessesByName(name).Where(p => { try { return p.MainModule?.FileName?.StartsWith(dir, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } }).Sum(p => { p.Refresh(); return p.PrivateMemorySize64; });

    [RealCoreFact]
    public async Task Cores_memory_grows_how_with_the_number_of_servers_in_the_pool()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var imported = RealData.ImportAll(); var nodes = imported.Select((x, i) => PlanNode.From(x.node, $"mem-{i}")).ToList();
        var main = nodes.First(n => n.Scheme == "vless"); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var report = new List<string>();
        var results = new List<(int Pool, long Sing, long Xray)>();
        // the real subscription holds few servers: a pool of 1700 is the real servers repeated under new ids (the owner has 1700+ in one subscription); the cost of an entry does not depend on which real server it repeats
        var scaled = Enumerable.Range(0, 1700).Select(i => nodes[i % nodes.Count] with { Id = $"mem-scaled-{i}", Name = $"{nodes[i % nodes.Count].Name} #{i}" }).Prepend(main).ToList();
        foreach (var pool in new[] { new List<PlanNode> { main }, nodes, scaled })
        {
            var work = Path.Combine(Path.GetTempPath(), "kvn-mem-" + Guid.NewGuid().ToString("N")[..8]);
            var plan = RuntimePlanner.PlanProxy(doc, main, new SystemPlanEnvironment(bundle, work), "default.json", pool);
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180)); await session.StartAsync(plan, cts.Token);
            await Task.Delay(TimeSpan.FromSeconds(12), cts.Token);   // the pool is built and the cores have settled
            var (sing, xray) = (PrivateBytes(bundle.Directory, "sing-box"), PrivateBytes(bundle.Directory, "xray"));
            var outbounds = plan["singbox_config"]!["outbounds"]!.AsArray().Count; var providerNodes = (plan["provider_payload"] as System.Text.Json.Nodes.JsonObject)?["outbounds"]?.AsArray().Count ?? 0;
            report.Add($"pool {pool.Count}: sing-box {sing / 1048576.0:0.0} MB, xray {xray / 1048576.0:0.0} MB, config outbounds {outbounds}, provider nodes {providerNodes}, xray processes {Process.GetProcessesByName("xray").Count(p => { try { return p.MainModule?.FileName?.StartsWith(bundle.Directory, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } })}");
            results.Add((pool.Count, sing, xray)); await session.StopAsync(); await Task.Delay(1500);
        }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "memory: " + string.Join(" | ", report) + Environment.NewLine);
        var (small, big) = (results[0], results[2]); Assert.True(big.Pool > small.Pool, "the real subscription holds more than one server");
        double perServerKb = ((big.Sing + big.Xray) - (small.Sing + small.Xray)) / 1024.0 / Math.Max(1, big.Pool - small.Pool);
        Assert.True(perServerKb < 1024, $"{perServerKb:0} KB per server is absurd: {string.Join(" | ", report)}");
    }
}
