using System.Diagnostics;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-02: "NaiveProxy servers lose the connection on the Windows client in TUN mode, the user reconnects constantly". A REAL TUN on win10 carried by the real Naive test key that answers (never printed), held for
/// 100 seconds under steady traffic: one request every 5 s that only the TUN can carry (no proxy), the session's state and the helper's own log lines recorded. A drop shows as a failed request, a state change or a core exit.
[Collection("RealCores")]
public class RealNaiveTunTests
{
    /// Owner 2026-12-28 («С юдп плохо работает и стримы лагают»): a browser whose QUIC the line cannot carry hears so at once and every time, and falls back to TCP. Windows keeps the ICMP refusal to itself (it reaches the adapter,
    /// the socket hears nothing), so the core answers in the words of QUIC (core patch quic-refusal). The two packets are the first ones of a real connection (quic-go, www.youtube.com). KVN_UDP_BROWSER: a runner opens a real
    /// browser while the line is up and looks at its packets.
    [RealTunFact]
    public async Task Naive_TUN_ends_the_QUIC_of_a_browser_at_once()
    {
        const int sockets = 60; Assert.True(RealNaiveSlotFactAttribute.KeyFiles.Count > 0, "no real NaiveProxy test key on this machine");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-naiveudp-" + Guid.NewGuid().ToString("N")[..8]);
        var node = PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-udp");
        var plan = RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns()); var told = new List<int>(); int silent = 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(300)); await session.StartAsync(plan, cts.Token); Assert.NotNull(session.TunInterface);
            using var direct = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
            for (int i = 0; ; i++) try { await direct.GetStringAsync("http://example.com/", cts.Token); break; } catch (Exception e) when (i < 4 && e is HttpRequestException or TaskCanceledException) { await Task.Delay(1000, cts.Token); }
            string up = Path.Combine(Path.GetTempPath(), "kvn-udp-up"), browsed = Path.Combine(Path.GetTempPath(), "kvn-udp-browsed");
            if (Environment.GetEnvironmentVariable("KVN_UDP_BROWSER") is not null) { File.WriteAllText(up, "1"); for (int i = 0; i < 170 && !File.Exists(browsed); i++) await Task.Delay(1000, cts.Token); }
            var server = (await System.Net.Dns.GetHostAddressesAsync("stun.cloudflare.com", System.Net.Sockets.AddressFamily.InterNetwork, cts.Token))[0];
            var hello = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "corpus", "quic-first-packets.bin")); int half = hello.Length / 2;
            for (int i = 0; i < sockets; i++)
            {
                using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp) { ReceiveTimeout = 1000 };
                socket.Connect(server, 443); var t = Stopwatch.StartNew();
                try { socket.Send(hello, 0, half, 0); socket.Send(hello, half, half, 0); if (socket.Receive(new byte[1500]) > 0) told.Add((int)t.ElapsedMilliseconds); } catch (System.Net.Sockets.SocketException) { silent++; }
                await Task.Delay(40, cts.Token);
            }
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        finally { await session.StopAsync(); }
        told.Sort(); var line = $"naive TUN, QUIC: {sockets} sockets, told {told.Count} (median {(told.Count > 0 ? told[told.Count / 2] : -1)} ms, longest {(told.Count > 0 ? told[^1] : -1)} ms), silent {silent}";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), line + Environment.NewLine); Assert.True(silent == 0 && told[sockets / 2] < 100, line);
    }

    [RealTunFact]
    public async Task Naive_TUN_holds_the_whole_machine_for_a_hundred_seconds_under_steady_traffic()
    {
        Assert.True(RealNaiveSlotFactAttribute.KeyFiles.Count > 0, "no real NaiveProxy test key on this machine");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-naivetun-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var node = PlanNode.From(LinkParser.ParseSingle(RealNaiveSlotFactAttribute.KeyText(0)), "naive-tun");
        var plan = RuntimePlanner.PlanTun(doc, node, new SystemPlanEnvironment(bundle, work, new BootstrapDns()), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), new BootstrapDns());
        var events = new List<string>(); var clock = Stopwatch.StartNew(); session.Event += e => { lock (events) events.Add($"{clock.Elapsed.TotalSeconds,6:0.0}s [{e.Kind}] {(e.Text.Length > 200 ? e.Text[..200] : e.Text)}"); };
        string timeline() { lock (events) return string.Join(" || ", events.TakeLast(14)); }
        var rounds = new List<string>(); int failed = 0; string? tun = null; var states = new List<string>();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200));
            await session.StartAsync(plan, cts.Token); tun = session.TunInterface; Assert.NotNull(tun); long upMs = clock.ElapsedMilliseconds;
            using var direct = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };   // no proxy: only the TUN can carry this
            for (int i = 0; i < 20; i++)
            {
                if (i == 8) Assert.True(await session.OpenBesideAsync(cts.Token), "the second connection did not come up in TUN mode: " + timeline());   // its client and relay must leave past the TUN like the first ones (2026-12-27)
                var t = Stopwatch.StartNew(); string result;
                try { var text = await direct.GetStringAsync("http://example.com/", cts.Token); result = text.Contains("Example Domain") ? "ok" : "wrong page"; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { result = e.GetType().Name + ": " + (e.InnerException?.Message ?? e.Message); }
                if (result != "ok") failed++;
                states.Add(session.State.ToString()); rounds.Add($"{clock.Elapsed.TotalSeconds:0}s {result} {t.ElapsedMilliseconds} ms {session.State}");
                await Task.Delay(TimeSpan.FromSeconds(5), cts.Token);
            }
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"naive TUN: up in {upMs} ms, {rounds.Count} rounds, {failed} failed; {string.Join(" | ", rounds.Where(r => !r.Contains(" ok ")).Take(6))}{Environment.NewLine}");
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        finally { await session.StopAsync(); }
        Assert.True(failed == 0 && states.All(s => s == "Connected"), $"{failed} of {rounds.Count} requests failed; states {string.Join(",", states.Distinct())}; rounds: {string.Join(" | ", rounds.Where(r => !r.Contains(" ok ")))} || events: {timeline()}");
    }
}
