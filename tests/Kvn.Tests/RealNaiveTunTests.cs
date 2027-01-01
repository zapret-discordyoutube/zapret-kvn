using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Services;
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

    /// An ordinary program of Windows (a UDP socket, no proxy) behind the TUN and a line whose exit takes UDP apart (KVN_TEST_NAIVE_UDP=1, KVN_TEST_NAIVE_KEY): the time of a server, a call alone and beside downloads at full speed, and UDP 443, which the exit does not carry.
    [RealTunFact]
    public async Task Naive_TUN_carries_a_call_beside_downloads()
    {
        if (Environment.GetEnvironmentVariable("KVN_TEST_NAIVE_UDP") != "1") return;   // no line that takes UDP here, nothing is claimed
        var d = Path.Combine(Path.GetTempPath(), "kvn-tuncall-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()); using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var log = new List<string>();
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(), TakesPackets = _ => true }; svc.Log += e => { lock (log) log.Add(e.Text); };
        try { await svc.ConnectAsync(server, TunnelMode.Tun, cts.Token); } catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        using var direct = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(60) };
        for (int i = 0; ; i++) try { using var r = await direct.GetAsync("https://www.gstatic.com/generate_204", cts.Token); break; } catch (Exception e) when (i < 4 && e is HttpRequestException or TaskCanceledException) { await Task.Delay(1000, cts.Token); }
        static Socket Program(IPAddress to, int port) { var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); s.Connect(to, port); return s; }
        async Task<string> AskAsync(string host, int port, byte[] ask) { using var s = Program((await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cts.Token))[0], port); using var t = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); t.CancelAfter(8_000); var c = Stopwatch.StartNew(); await s.SendAsync(ask, t.Token); try { int n = await s.ReceiveAsync(new byte[2000], t.Token); return $"{n} bytes in {c.ElapsedMilliseconds} ms"; } catch (OperationCanceledException) { return "silent"; } catch (SocketException e) { return $"{e.SocketErrorCode} in {c.ElapsedMilliseconds} ms"; } }
        async Task<(int Sent, int Heard, double Median, double P95)> TalkAsync()
        {
            using var s = Program((await Dns.GetHostAddressesAsync("stun.cloudflare.com", AddressFamily.InterNetwork, cts.Token))[0], 3478); var at = new long[2048]; var took = new List<double>(); using var stop = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var reader = Task.Run(async () => { var b = new byte[2000]; while (true) try { int n = await s.ReceiveAsync(b, stop.Token); if (n >= 20 && b[0] == 1 && b[1] == 1) took.Add(Stopwatch.GetElapsedTime(at[b[8] << 8 | b[9]]).TotalMilliseconds); } catch (OperationCanceledException) { return; } catch (SocketException) { } });
            int sent = 0; for (var c = Stopwatch.StartNew(); c.Elapsed.TotalSeconds < 20; sent++) { var ask = new byte[20]; ask[1] = 1; ask[4] = 0x21; ask[5] = 0x12; ask[6] = 0xA4; ask[7] = 0x42; ask[8] = (byte)(sent >> 8); ask[9] = (byte)sent; at[sent] = Stopwatch.GetTimestamp(); await s.SendAsync(ask, cts.Token); await Task.Delay(20, cts.Token); }
            await Task.Delay(2_000, cts.Token); stop.Cancel(); await reader; took.Sort(); return took.Count == 0 ? (sent, 0, -1, -1) : (sent, took.Count, took[took.Count / 2], took[took.Count * 95 / 100]);
        }
        // only the first of the two packets of a hello: the core waits 300 ms for the second one before it refuses, a whole hello is refused in 1 ms (the test above)
        var clockAsk = new byte[48]; clockAsk[0] = 0x23; var time = await AskAsync("time.cloudflare.com", 123, clockAsk); var hello = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "corpus", "quic-first-packets.bin")); var quic = await AskAsync("www.youtube.com", 443, hello[..(hello.Length / 2)]);
        var alone = await TalkAsync(); long came = 0; using var end = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        var downloads = Enumerable.Range(0, 3).Select(_ => Task.Run(async () => { var b = new byte[1 << 18]; while (!end.IsCancellationRequested) try { await using var s = await direct.GetStreamAsync("https://dl.google.com/android/repository/commandlinetools-linux-11076708_latest.zip", end.Token); for (int n; (n = await s.ReadAsync(b, end.Token)) > 0;) Interlocked.Add(ref came, n); } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { } })).ToArray();
        await Task.Delay(4_000, cts.Token); long before = Interlocked.Read(ref came); var clock = Stopwatch.StartNew(); var beside = await TalkAsync(); double speed = (Interlocked.Read(ref came) - before) * 8e-6 / clock.Elapsed.TotalSeconds; end.Cancel(); await Task.WhenAll(downloads);
        await svc.DisconnectAsync();
        var said = $"naive TUN call: time {time}; port 443 {quic}; alone {alone.Heard} of {alone.Sent}, median {alone.Median:0} ms, 95 % {alone.P95:0} ms; beside {speed:0.0} Mbit/s {beside.Heard} of {beside.Sent}, median {beside.Median:0} ms, 95 % {beside.P95:0} ms"; File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), said + Environment.NewLine);
        Assert.True(speed > 5, "the downloads did not go on, nothing is proven: " + said); Assert.True(time.Contains("48 bytes") && quic.Contains("bytes") && alone.Heard >= alone.Sent * 0.95 && beside.Heard >= beside.Sent * 0.95 && beside.Median < alone.Median + 150, said);
    }
}
