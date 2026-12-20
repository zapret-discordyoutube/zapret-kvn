using System.Diagnostics;
using System.Net;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;

namespace Kvn.Tests;

/// Owner 2026-12-20 «доделай NaiveProxy на Windows перед выпуском»: naive.exe dials the server through the loopback relay of the bundle's sing-box,
/// whose dialer races fresh sockets while a connect stays silent (tools/cores/core-patches/dial-race.patch). The REAL test key, the real cores, proxy mode.
[Collection("RealCores")]
public class NaiveRelayTests
{
    static async Task<(List<string> Events, long ConnectedMs)> Connect(bool race)
    {
        var node = PlanNode.From(LinkParser.ParseSingle(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()), "naive-relay");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-nrelay-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var plan = RuntimePlanner.PlanProxy(doc, node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns()) { NaiveDialRace = race };
        var events = new List<string>(); var clock = Stopwatch.StartNew(); long connectedMs;
        session.Event += e => { lock (events) events.Add($"{clock.ElapsedMilliseconds,6} [{e.Kind}] {(e.Text.Length > 220 ? e.Text[..220] : e.Text)}"); };
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await session.StartAsync(plan, cts.Token); connectedMs = clock.ElapsedMilliseconds;
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); throw; }
        finally { await session.StopAsync(); }
        await Task.Delay(500);
        Assert.Equal(0, RealCoreTests.CoreProcessesRunning(bundle.Directory));   // the relay ends with the session too
        return (events, connectedMs);
    }

    [RealNaiveFact]
    public async Task Real_NaiveProxy_key_carries_a_page_through_the_racing_relay_and_without_it()
    {
        // alternating, three times each: the first connect of a run also pays the cold DoH lookup
        var relayMs = new List<long>(); var plainMs = new List<long>();
        var relayStart = new List<string>();
        for (int round = 0; round < 6; round++)
        {
            var (withRelay, ms) = await Connect(race: true); relayMs.Add(ms);
            if (ms > 4000) lock (withRelay) File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"naive relay: slow connect through the relay ({ms} ms): " + string.Join(" | ", withRelay) + Environment.NewLine);
            lock (withRelay) relayStart.AddRange(withRelay.Where(e => e.Contains("[naive][stage=relay]")).Select(e => System.Text.RegularExpressions.Regex.Match(e, @"за (\d+) мс").Groups[1].Value));
            lock (withRelay)
            {
                Assert.Contains(withRelay, e => e.Contains("[naive][stage=relay]"));
                Assert.Contains(withRelay, e => e.Contains("naive-relay запущен"));
            }
            var (plain, ms2) = await Connect(race: false); plainMs.Add(ms2);
            if (ms2 > 4000) lock (plain) File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"naive relay: slow connect without the relay ({ms2} ms): " + string.Join(" | ", plain) + Environment.NewLine);
            lock (plain) Assert.DoesNotContain(plain, e => e.Contains("naive-relay"));
        }
        static long Median(List<long> v) { var s = v.OrderBy(x => x).ToList(); return s[s.Count / 2]; }
        var line = $"naive relay: connect ms through the relay {string.Join(" ", relayMs)} (median {Median(relayMs)}), without {string.Join(" ", plainMs)} (median {Median(plainMs)}); relay ready in ms {string.Join(" ", relayStart)}";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), line + Environment.NewLine);
        Console.WriteLine("[naive-relay] " + line);
    }

    /// The server port comes from the helper config the planner really builds for the real key.
    [RealNaiveFact]
    public void The_relay_targets_the_port_of_the_real_key()
    {
        var node = PlanNode.From(LinkParser.ParseSingle(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()), "naive-relay");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-nrelay-" + Guid.NewGuid().ToString("N")[..8]);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work), "default.json");
        var config = (System.Text.Json.Nodes.JsonObject)plan["naive_sidecar"]!["config"]!;
        var uri = new Uri(config["proxy"]!.ToString());
        Assert.Equal(uri.Port, NaiveRelay.ServerPort(config));
    }
}
