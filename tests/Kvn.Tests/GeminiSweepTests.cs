using System.Net;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// A sweep, not a gate (KVN_SERVICE_SWEEP=gemini, run by hand on win10): every real server of the test subscription carries a real tunnel in turn, and the service check of the app (ServiceCheck: the names open, and the
/// API's own answer «user location is not supported») runs through it. Written for the report of 2026-12-21 «Gemini через раз работает, не на всех серверах»: is it the app or the exits? The log (TEMP\kvn-service-sweep.log)
/// names each server and its verdict; nothing is asserted beyond «the sweep ran».
[Collection("RealCores")]
public class GeminiSweepTests
{
    /// Where Google sends this exit: AI Studio redirects an unsupported country to the «available regions» page; the Gemini app page is fetched with its final address and a few words of its text.
    static async Task<string> RegionMarkers(int port, CancellationToken ct)
    {
        string Short(string s) => s.Length > 90 ? s[..90] : s;
        var parts = new List<string>();
        foreach (var (url, follow) in new[] { ("https://aistudio.google.com/", false), ("https://gemini.google.com/app", true) })
        {
            try
            {
                using var handler = new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{port}"), UseProxy = true, AllowAutoRedirect = follow, MaxAutomaticRedirections = 8 };
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) }; http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", ServiceCheck.UserAgent); http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.8");
                using var r = await http.GetAsync(url, ct); var body = await r.Content.ReadAsStringAsync(ct);
                var loc = r.Headers.Location?.ToString() ?? r.RequestMessage?.RequestUri?.ToString() ?? "";
                var words = new[] { "available-regions", "not supported", "isn't supported", "isn’t supported", "not available in your", "unsupported" }.Where(w => body.Contains(w, StringComparison.OrdinalIgnoreCase) || loc.Contains(w, StringComparison.OrdinalIgnoreCase));
                parts.Add($"{new Uri(url).Host} {(int)r.StatusCode} -> {Short(loc)} len {body.Length}{(words.Any() ? " [" + string.Join(",", words) + "]" : "")}");
            }
            catch (Exception e) { parts.Add($"{new Uri(url).Host} failed {e.GetType().Name}"); }
        }
        return string.Join(" | ", parts);
    }

    [RealCoreFact]
    public async Task Sweep_a_service_over_every_real_server()
    {
        var key = Environment.GetEnvironmentVariable("KVN_SERVICE_SWEEP"); if (string.IsNullOrEmpty(key)) return;
        var spec = ServiceCheck.Services.Single(s => s.Key == key); var log = Path.Combine(Path.GetTempPath(), "kvn-service-sweep.log"); File.WriteAllText(log, $"{DateTime.Now:O} sweep {key}{Environment.NewLine}");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir);
        var only = Environment.GetEnvironmentVariable("KVN_SERVICE_SWEEP_ONLY") ?? ""; var nodes = RealData.ImportAll().Where(x => only.Length == 0 || x.node.Name.Contains(only, StringComparison.OrdinalIgnoreCase)).Select((x, i) => (x.source, x.node, plan: PlanNode.From(x.node, $"real-{x.source}-{i}"))).GroupBy(n => n.plan.Server + ":" + n.plan.Port).Select(g => g.First()).ToList();
        int ran = 0;
        foreach (var (source, node, pn) in nodes)
        {
            var work = Path.Combine(Path.GetTempPath(), "kvn-sweep-" + Guid.NewGuid().ToString("N")[..8]); string line;
            try
            {
                var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), pn, new SystemPlanEnvironment(bundle, work), "default.json");
                await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns());
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45)); await session.StartAsync(plan, cts.Token);
                    var v = await ServiceCheck.CheckServiceAsync(session.HttpPort, spec, cts.Token);
                    line = $"{source,-9} {pn.Core,-8} {node.Name} | {v.Code} | " + await RegionMarkers(session.HttpPort, cts.Token);
                    ran++;
                }
                finally { await session.StopAsync(); }
            }
            catch (Exception e) { line = $"{source,-9} {pn.Core,-8} {node.Name} | start failed: {e.GetType().Name}: {e.Message.Split('\n')[0]}"; }
            File.AppendAllText(log, line + Environment.NewLine);
            try { Directory.Delete(work, true); } catch (Exception) { }
        }
        File.AppendAllText(log, $"done, {ran} of {nodes.Count} servers checked{Environment.NewLine}");
        Assert.True(ran > 0, "no server started");
    }
}
