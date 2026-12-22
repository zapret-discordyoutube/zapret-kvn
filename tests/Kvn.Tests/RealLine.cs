using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The tests that check something ELSE than the connect (a password on a port, UDP, the silent network) must begin on a line that already answers. About one first connection in ten to the test server is silent for 5-7 seconds
/// (2026-12-22, 124 starts with the logs of both cores: sing-box hands the connection on within 0.3 s, then no answer comes; the core of 1.0.4 and the smaller one of 1.0.5 alike), and a test with one single try then fails for the server.
/// What each test asserts is unchanged; the silence is printed, so it does not disappear from the log.
static class RealLine
{
    /// The VLESS server of these tests: one that carries 2 MB at once right now, not simply the first of the subscription. Measured 2026-12-22 in the evening, 11 starts each: the first server failed 6 times (silent start, a download at
    /// 1 Mbit/s that ran out of time), two others none, and three release gates in a row stopped on whichever test met the bad moment. Chosen once per run, among five servers spread over the list; the choice is printed by its place in the list.
    public static Kvn.Import.ImportedNode Vless() => Chosen.Value;
    static readonly Lazy<Kvn.Import.ImportedNode> Chosen = new(() => Task.Run(ChooseAsync).GetAwaiter().GetResult());

    static async Task<Kvn.Import.ImportedNode> ChooseAsync()
    {
        var all = RealData.ImportAll().Where(x => x.source == "vless").Select(x => x.node).ToList(); if (!File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"))) return all[0];
        var notes = new List<string>(); (Kvn.Import.ImportedNode Node, int Place, double Seconds)? best = null;
        foreach (int place in new[] { all.Count / 2, all.Count * 3 / 4, all.Count / 4, 0, all.Count / 8 }.Distinct())
        {
            var work = Path.Combine(Path.GetTempPath(), "kvn-line-" + Guid.NewGuid().ToString("N")[..8]); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            try
            {
                var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), PlanNode.From(all[place], "line-" + place), new SystemPlanEnvironment(new CoreBundle(RealCoreFactAttribute.CoreDir), work), "default.json");
                await using var session = new ConnectionSession(new CoreBundle(RealCoreFactAttribute.CoreDir), Path.Combine(work, "runtime")); await session.StartAsync(plan, cts.Token);
                try
                {
                    using var client = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(12) };
                    using (var first = await client.GetAsync("https://www.google.com/generate_204", cts.Token)) first.EnsureSuccessStatusCode();
                    using var ask = new HttpRequestMessage(HttpMethod.Get, "https://ams.download.datapacket.com/100mb.bin"); ask.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 1_999_999);
                    var clock = System.Diagnostics.Stopwatch.StartNew(); using var reply = await client.SendAsync(ask, cts.Token); double seconds = (await reply.Content.ReadAsByteArrayAsync(cts.Token)).Length >= 2_000_000 ? clock.Elapsed.TotalSeconds : 99;
                    notes.Add($"#{place} {seconds:0.0} s"); if (best is null || seconds < best.Value.Seconds) best = (all[place], place, seconds); if (seconds <= 4) break;
                }
                finally { await session.StopAsync(); }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or SessionException) { notes.Add($"#{place} {e.GetType().Name}"); }
        }
        Console.WriteLine($"[real-line] 2 MB through the servers: {string.Join(", ", notes)}; the tests use #{best?.Place}");
        return best?.Node ?? throw new InvalidOperationException("no server of the test subscription carries 2 MB right now: " + string.Join(", ", notes));
    }

    public static async Task AnswersAsync(ConnectionSession session, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); string last = "";
        for (int i = 1; i <= 6; i++)
        {
            using var client = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.InternalHttpPort}"), UseProxy = true, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromSeconds(10) };
            try { using var r = await client.GetAsync("https://www.google.com/generate_204", ct); if ((int)r.StatusCode == 204) { if (i > 1) Console.WriteLine($"[real-line] the server answered at try {i}, after {clock.ElapsedMilliseconds} ms; before that: {last}"); return; } last = $"HTTP {(int)r.StatusCode}"; }
            catch (HttpRequestException e) { last = e.HttpRequestError.ToString(); } catch (TaskCanceledException) when (!ct.IsCancellationRequested) { last = "10 s of silence"; }
            await Task.Delay(1000, ct);
        }
        Assert.Fail($"the test server did not answer 6 times in {clock.Elapsed.TotalSeconds:0} s ({last}): this says nothing about what the test checks");
    }
}
