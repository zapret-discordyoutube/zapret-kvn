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

    /// The names Google's AI programs ask on a PC: the Gemini app and the Google app, AI Studio, NotebookLM, Gemini CLI, Antigravity (from the report of 2026-12-22 and the programs' own requests).
    public static readonly string[] GoogleNames = { "gemini.google.com", "geminiweb-pa.clients6.google.com", "generativelanguage.googleapis.com", "aistudio.google.com", "alkalimakersuite-pa.clients6.google.com", "notebooklm.google.com", "notebooklm-pa.googleapis.com",
        "cloudcode-pa.googleapis.com", "daily-cloudcode-pa.googleapis.com", "proactivebackend-pa.googleapis.com", "alkalimining-pa.googleapis.com", "ai.google.dev", "antigravity.google", "antigravity-unleash.goog", "accounts.google.com", "oauth2.googleapis.com", "www.googleapis.com",
        "play.google.com", "www.google.com", "www.gstatic.com", "fonts.gstatic.com", "ssl.gstatic.com", "apis.google.com", "ogs.google.com", "clients6.google.com", "content-push.googleapis.com", "signaler-pa.clients6.google.com", "waa-pa.clients6.google.com", "lh3.googleusercontent.com",
        "csp.withgoogle.com", "jnn-pa.googleapis.com", "discovery-pa.googleapis.com", "people-pa.clients6.google.com", "firebaseinstallations.googleapis.com", "update.googleapis.com", "dl.google.com", "redirector.gvt1.com" };

    /// One A query over TCP to 8.8.8.8:53 through the local proxy: the core sniffs DNS, takes it over and answers by its own DNS rules, which is where a program under TUN gets its address too.
    static async Task<string[]> AddressesAsync(int port, string name, CancellationToken ct)
    {
        using var tcp = new System.Net.Sockets.TcpClient(); await tcp.ConnectAsync(IPAddress.Loopback, port, ct); var s = tcp.GetStream(); await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes("CONNECT 8.8.8.8:53 HTTP/1.1\r\nHost: 8.8.8.8:53\r\n\r\n"), ct);
        var head = new List<byte>(); var one = new byte[1]; while (!(head.Count >= 4 && head[^1] == 10 && head[^3] == 10)) { if (await s.ReadAsync(one, ct) == 0) return new[] { "closed" }; head.Add(one[0]); }
        var q = new List<byte> { 0x4b, 0x56, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; foreach (var label in name.Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); } q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        await s.WriteAsync(new[] { (byte)(q.Count >> 8), (byte)q.Count }.Concat(q).ToArray(), ct); var len = new byte[2]; await s.ReadExactlyAsync(len, ct); var a = new byte[len[0] << 8 | len[1]]; await s.ReadExactlyAsync(a, ct);
        int at = q.Count; var found = new List<string>(); int answers = a[6] << 8 | a[7];
        for (int i = 0; i < answers; i++) { while (a[at] != 0 && (a[at] & 0xC0) == 0) at += a[at] + 1; at += a[at] == 0 ? 1 : 2; int type = a[at] << 8 | a[at + 1], size = a[at + 8] << 8 | a[at + 9]; at += 10; if (type == 1) found.Add(new IPAddress(a.AsSpan(at, 4)).ToString()); at += size; }
        return found.Count > 0 ? found.ToArray() : new[] { $"rcode {a[3] & 15}" };
    }

    static async Task<string> GoogleAddresses(int port, CancellationToken ct)
    {
        var parts = await Task.WhenAll(GoogleNames.Select(async n => { using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(8000); try { return n + "=" + string.Join("/", await AddressesAsync(port, n, limit.Token)); } catch (Exception e) { return n + "=" + e.GetType().Name; } }));
        return string.Join(" ", parts);
    }

    /// Does Google show this exit the page «suspicious traffic» (a 302 to /sorry/)? One plain search, as a person's browser asks it.
    static async Task<string> SorryPage(int port, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{port}"), AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) }; http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", ServiceCheck.UserAgent);
            using var r = await http.GetAsync("https://www.google.com/search?q=weather+paris", ct); var loc = r.Headers.Location?.ToString() ?? ""; return $"search {(int)r.StatusCode}{(loc.Contains("/sorry/") ? " SORRY" : loc.Length > 0 ? " -> " + loc[..Math.Min(60, loc.Length)] : "")}";
        }
        catch (Exception e) { return "search failed " + e.GetType().Name; }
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
                    line = $"{source,-9} {pn.Core,-8} {node.Name} | {v.Code} | " + await RegionMarkers(session.HttpPort, cts.Token) + " | " + await SorryPage(session.HttpPort, cts.Token) + " | " + await GoogleAddresses(session.HttpPort, cts.Token);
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
