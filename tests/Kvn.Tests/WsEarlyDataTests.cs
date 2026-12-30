using System.Diagnostics; using System.Text.Json.Nodes; using System.Net; using Kvn.Cores; using Kvn.Services; using Xunit;
namespace Kvn.Tests;

/// Measurement, not a check: the first answer over WebSocket lines with and without early data ("?ed=2560": the first bytes of the program travel in the Upgrade request, one round trip less), through the whole program with real lines.
/// KVN_WS_EARLY = how many requests per line and way. The result goes to kvn-ws-early.log; entries are numbers.
public sealed class WsEarlyFactAttribute : FactAttribute { public WsEarlyFactAttribute() { if (Environment.GetEnvironmentVariable("KVN_WS_EARLY") is not { Length: > 0 }) Skip = "a measurement: set KVN_WS_EARLY"; else if (new RealCoreFactAttribute().Skip is { } why) Skip = why; } }

[Collection("RealCores")]
public class WsEarlyDataTests
{
    [WsEarlyFact]
    public async Task The_first_answer_with_and_without_early_data()
    {
        int rounds = int.Parse(Environment.GetEnvironmentVariable("KVN_WS_EARLY")!); var log = Path.Combine(Path.GetTempPath(), "kvn-ws-early.log"); File.Delete(log); using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(25));
        var d = Path.Combine(Path.GetTempPath(), "kvn-wse-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var lib = new Library(new StateStore(Path.Combine(d, "all.dat")), new SubscriptionService());
        if (Environment.GetEnvironmentVariable("KVN_WS_ENTRIES") is { Length: > 0 } wanted)
        {   // today's lines of these entries, from the subscription of the test person
            var file = JsonNode.Parse(File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kvn-test-subscription")))!; var all = new Library(new StateStore(Path.Combine(d, "today.dat")), new SubscriptionService());
            await all.AddSubscriptionAsync("today", file["vless_subscription_url"]!.ToString()); foreach (var s in all.State.Servers.Where(s => s.Link.Contains("type=ws") && wanted.Split(',').Contains(LineFailover.EntryKey(s.Server)))) lib.AddLink(s.Link);
        }
        else foreach (var n in RealData.ImportAll().Where(x => x.source == "vless")) if (n.node.Link.Contains("type=ws")) lib.AddLink(n.node.Link);
        var lines = lib.State.Servers.GroupBy(s => LineFailover.EntryKey(s.Server)).Select(g => g.First()).ToList(); File.AppendAllText(log, $"ws lines {lib.State.Servers.Count}, entries {lines.Count}\n"); int number = 0;
        foreach (var line in lines.Take(12))
        {
            number++; var ways = new (string Name, List<double?> Took)[] { ("plain", new()), ("early", new()) };
            try
            {
                // one core at a time: two of them would share the cache file of the core folder. Blocks of five by turns, so that a bad minute of the path falls on both.
                for (int block = 0; block < rounds / 5 * 2; block++)
                {
                    bool early = block % 4 is 1 or 2; var paths = new AppPaths(d, Path.Combine(d, $"data{number}-{block}")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
                    var own = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = own.AddLink(early ? System.Text.RegularExpressions.Regex.Replace(line.Link, "([?&]path=[^&#]*)", m => m.Value + (m.Value.Contains("%3F") ? "%26" : "%3F") + "ed%3D2560") : line.Link);
                    await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token);
                    for (int n = 0; n < 5; n++)
                    {
                        using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(15) }; var clock = Stopwatch.StartNew(); var took = ways[early ? 1 : 0].Took;
                        try { using var r = await http.GetAsync("http://cp.cloudflare.com/generate_204", cts.Token); took.Add(r.StatusCode == HttpStatusCode.NoContent ? clock.Elapsed.TotalMilliseconds : null); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cts.IsCancellationRequested) { took.Add(null); }
                        await Task.Delay(300, cts.Token);
                    }
                }
            }
            catch (SessionException e) { File.AppendAllText(log, $"entry {number}: did not start, {e.Kind}\n"); }
            foreach (var (name, took) in ways) { var good = took.OfType<double>().Order().ToList(); File.AppendAllText(log, $"entry {number} {name}: {string.Concat(took.Select(t => t is null ? 'x' : t > 3000 ? 'o' : '.'))} {good.Count}/{took.Count}{(good.Count > 0 ? $" median {good[good.Count / 2]:0} worst tenth {good[good.Count * 9 / 10]:0}" : "")}\n"); }
        }
    }
}
