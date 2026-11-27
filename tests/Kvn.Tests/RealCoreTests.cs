using System.Diagnostics;
using System.Net;
using Kvn.Cores;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Real cores, real server: needs the native core bundle (KVN_CORE_DIR, default C:\Users\privacy\kvn-next-core) and the real test subscription.
public sealed class RealCoreFactAttribute : FactAttribute
{
    public static string CoreDir => Environment.GetEnvironmentVariable("KVN_CORE_DIR") is { Length: > 0 } d ? d : @"C:\Users\privacy\kvn-next-core";
    public RealCoreFactAttribute() { if (!RealData.Available || !File.Exists(Path.Combine(CoreDir, "sing-box.exe"))) Skip = "no real core bundle or real test data here"; }
}

public class RealCoreTests
{
    static int CoreProcessesRunning(string dir) => new[] { "xray", "sing-box" }.SelectMany(Process.GetProcessesByName).Count(p => { try { return p.MainModule?.FileName?.StartsWith(dir, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } });

    static async Task PageThroughTunnel(string source, bool expectXray)
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-m3-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var imported = RealData.ImportAll(); int index = imported.FindIndex(x => x.source == source); Assert.True(index >= 0);
        var plan = RuntimePlanner.PlanProxy(doc, PlanNode.From(imported[index].node, $"real-{index}"), new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); var clock = Stopwatch.StartNew(); long connectedMs = 0, pageMs = 0, probeMs = 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await session.StartAsync(plan, cts.Token); connectedMs = clock.ElapsedMilliseconds;
            Assert.Equal(SessionState.Connected, session.State);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            var page = Stopwatch.StartNew(); var body = await http.GetStringAsync("http://example.com/", cts.Token); pageMs = page.ElapsedMilliseconds;
            Assert.Contains("Example Domain", body);
            probeMs = (long)(await session.ProbeAsync(ct: cts.Token)).TotalMilliseconds;
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        finally { await session.StopAsync(); }
        await Task.Delay(500);
        Assert.Equal(0, CoreProcessesRunning(bundle.Directory));   // no core outlives the session
        Assert.False(Directory.Exists(Path.Combine(work, "runtime")), "configs with secrets must be deleted");
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"{source}: connected in {connectedMs} ms, first page {pageMs} ms, probe {probeMs} ms{Environment.NewLine}");
    }

    [RealCoreFact] public Task Real_VLESS_server_brings_a_real_page_through_Xray_and_sing_box_in_proxy_mode() => PageThroughTunnel("vless", true);
    [RealCoreFact] public Task Real_Hysteria2_server_brings_a_real_page_through_Hysteria_and_sing_box_in_proxy_mode() => PageThroughTunnel("hysteria2", false);
}
