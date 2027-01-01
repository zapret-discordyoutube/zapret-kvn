using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Kvn.Services;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// KVN_TEST_NAIVE_UDP=1 says that the real NaiveProxy key of this machine is a line whose exit takes UDP apart ("udp":"uot2-own" of the service).
public sealed class RealNaiveCallFactAttribute : FactAttribute { public RealNaiveCallFactAttribute() { if (Environment.GetEnvironmentVariable("KVN_TEST_NAIVE_UDP") != "1") Skip = "no real NaiveProxy line that takes UDP here"; else if (new RealNaiveFactAttribute().Skip is { } why) Skip = why; } }

/// Calls and games through a NaiveProxy line (owner 2026-12-29: «Когда у нас заработает UDP на наив прокси, нужно сделать так, чтобы наша программа умела с этим работать»). The real program, cores and server; a socket asks a real STUN
/// server twenty times a second, as a call does, while the connection under it is replaced, renewed, paused and loses its own client.
[Collection("RealCores")]
public class RealNaiveCallTests
{
    /// One socket of a program behind the SOCKS port of the app.
    sealed class Call : IDisposable
    {
        readonly TcpClient _control = new(); readonly Socket _udp = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); readonly CancellationTokenSource _stop = new(), _mute = new(); readonly long[] _sent = new long[65536]; ushort _next; public readonly List<double> Delays = new(); long _lastTicks;
        public static async Task<Call> StartAsync(int socksPort, CancellationToken ct)
        {
            var c = new Call(); await c._control.ConnectAsync(IPAddress.Loopback, socksPort, ct); var s = c._control.GetStream(); await s.WriteAsync(new byte[] { 5, 1, 0 }, ct); var b = new byte[10]; await s.ReadExactlyAsync(b.AsMemory(0, 2), ct);
            await s.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, ct); await s.ReadExactlyAsync(b, ct); Assert.Equal(0, b[1]); c._udp.Connect(IPAddress.Loopback, b[8] << 8 | b[9]);
            _ = Task.Run(c.SendAsync); _ = Task.Run(c.ReadAsync); return c;
        }
        async Task SendAsync()
        {
            var host = System.Text.Encoding.ASCII.GetBytes("stun.cloudflare.com");
            try { while (true) { var id = _next++; _sent[id] = Stopwatch.GetTimestamp(); var p = new byte[] { 0, 0, 0, 3, (byte)host.Length }.Concat(host).Concat(new byte[] { 3478 >> 8, 3478 & 255, 0, 1, 0, 0, 0x21, 0x12, 0xA4, 0x42, (byte)(id >> 8), (byte)id }).Concat(new byte[10]).ToArray(); await _udp.SendAsync(p, _stop.Token); await Task.Delay(50, _mute.Token); } }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
        async Task ReadAsync()
        {
            var b = new byte[2048];
            while (!_stop.IsCancellationRequested)
                try { int n = await _udp.ReceiveAsync(b, _stop.Token); int at = Enumerable.Range(4, Math.Max(0, n - 12)).FirstOrDefault(i => b[i] == 1 && b[i + 1] == 1 && b[i + 4] == 0x21 && b[i + 5] == 0x12 && b[i + 6] == 0xA4); if (at == 0) continue; lock (Delays) Delays.Add(Stopwatch.GetElapsedTime(_sent[b[at + 8] << 8 | b[at + 9]]).TotalMilliseconds); Interlocked.Exchange(ref _lastTicks, Stopwatch.GetTimestamp()); }
                catch (SocketException) { } catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
        }
        public int Sent => _next;
        /// No more questions, the answers are still read.
        public void Mute() => _mute.Cancel();
        public int Answers { get { lock (Delays) return Delays.Count; } }
        public async Task<bool> SpeaksAsync(double seconds, CancellationToken ct) { int from = Answers; for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until;) { if (Answers >= from + 10) return true; await Task.Delay(50, ct); } return false; }
        public void Dispose() { _mute.Cancel(); _stop.Cancel(); _udp.Dispose(); _control.Dispose(); }
    }

    static Process[] Clients() => Process.GetProcessesByName("naive").Concat(Process.GetProcessesByName("naive.exe")).ToArray();   // the second name: a run on Linux

    /// Any real line: the client of the packets comes up beside the main one, costs the start nothing the person notices and goes with the session.
    [RealNaiveFact]
    public async Task The_client_of_the_packets_comes_and_goes_with_the_session()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-packets-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()); using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3)); int before = Clients().Length;
        foreach (var takes in new[] { false, true })
        {
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(), TakesPackets = _ => takes }; var clock = Stopwatch.StartNew(); await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); var up = clock.ElapsedMilliseconds;
            Assert.Equal(takes ? 2 : 1, Clients().Length - before); long memory = Clients().Sum(p => p.PrivateMemorySize64) >> 20;
            using (var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(30) }) using (var r = await http.GetAsync("https://www.gstatic.com/generate_204", cts.Token)) Assert.Equal(204, (int)r.StatusCode);
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"naive clients {(takes ? 2 : 1)}: up in {up} ms, {memory} MB\n");
            await svc.DisconnectAsync(); await Task.Delay(500, cts.Token); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir));
        }
    }

    /// The line moves to another server (a planned restart): the call goes on where it began, and when it has ended the next one goes through the new server. One key under two names stands for the two servers when there is no second line that takes UDP.
    [RealNaiveCallFact]
    public async Task A_call_goes_on_when_the_line_moves_and_the_next_one_begins_on_the_new_server()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-callmove-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var key = File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim(); var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var first = lib.AddLink(key); var second = new Library(new StateStore(paths.StateFile + "2"), new SubscriptionService()).AddLink(key.Split('#')[0] + "#second"); int before = Clients().Length;
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(), TakesPackets = _ => true }; var log = new List<string>(); svc.Log += e => { lock (log) log.Add(e.Text); }; string Lines() { lock (log) return string.Join(Environment.NewLine, log.TakeLast(40)); } int Said(string words) { lock (log) return log.Count(l => l.Contains(words)); }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); await svc.ConnectAsync(first, TunnelMode.Proxy, cts.Token); Assert.Equal(2, Clients().Length - before);
        using (var call = await Call.StartAsync(svc.SocksPort, cts.Token))
        {
            Assert.True(await call.SpeaksAsync(15, cts.Token), "no answer to a packet\n" + Lines()); Assert.True(await svc.TrySwitchAsync(second, cts.Token, keepOpen: true), Lines()); Assert.Equal(second.Id, svc.Current?.Id);
            await Task.Delay(TimeSpan.FromSeconds(20), cts.Token); int heard = call.Answers; Assert.True(await call.SpeaksAsync(5, cts.Token), "the call ended with the move\n" + Lines()); Assert.True(heard > 300, "answers in 20 s: " + heard); Assert.Equal(1, Said("для него отдельное соединение"));
        }
        for (var until = DateTime.UtcNow.AddSeconds(60); (Said("для него отдельное соединение") < 2 || Clients().Length - before > 2) && DateTime.UtcNow < until;) await Task.Delay(500, cts.Token);
        Assert.Equal(2, Said("для него отдельное соединение")); Assert.Equal(2, Clients().Length - before);
        using (var next = await Call.StartAsync(svc.SocksPort, cts.Token)) Assert.True(await next.SpeaksAsync(15, cts.Token), "no call through the new server\n" + Lines());
        await svc.DisconnectAsync(); await Task.Delay(500); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir));
    }

    [RealNaiveCallFact]
    public async Task A_call_has_a_connection_of_its_own_and_lives_through_what_happens_to_the_other_one()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-call-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()); int before = Clients().Length;
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(), TakesPackets = _ => true }; var log = new List<string>(); svc.Log += e => { lock (log) log.Add(e.Text); }; string Lines() { lock (log) return string.Join(Environment.NewLine, log.TakeLast(40)); }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); try { await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); } catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message}\n{string.Join("\n", e.Tail.TakeLast(12))}"); }
        // without an answer of the trusted DNS the clients dial the server themselves, and there is no relay to renew or to stop: another start
        for (int i = 0; i < 4 && !svc.CanRenewServerConnection; i++) { await svc.DisconnectAsync(); await Task.Delay(1000, cts.Token); await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); }
        Assert.True(svc.CanRenewServerConnection, "the trusted DNS does not know the server"); int Naives() => Clients().Length - before;
        async Task Page() { using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(30) }; try { using var r = await http.GetAsync("https://www.gstatic.com/generate_204", cts.Token); Assert.Equal(204, (int)r.StatusCode); } catch (HttpRequestException e) { Assert.Fail(DateTime.Now.ToString("HH:mm:ss.fff") + " no page: " + (e.InnerException ?? e).Message + "\n" + Lines()); } }
        Assert.Equal(2, Naives()); await Page();
        using var call = await Call.StartAsync(svc.SocksPort, cts.Token); Assert.True(await call.SpeaksAsync(15, cts.Token), "no answer to a packet\n" + Lines());

        var said = UdpNumbers.Parse((await svc.PacketReportAsync(probe: true, cts.Token))?.Text); Assert.NotNull(said); Assert.True(said.Active == 1 && said.Opened == 1 && said.PacketsUp > 0 && said.RttAsked == 5 && said.Rtts.Count > 0, said.ToString());

        // new requests get another connection, the first client goes: the same socket is still heard
        Assert.True(await svc.OpenBesideAsync(cts.Token), Lines()); await Page(); Assert.True(await call.SpeaksAsync(5, cts.Token), "the call ended with the second connection\n" + Lines());
        for (var until = DateTime.UtcNow.AddSeconds(60); Naives() > 2 && DateTime.UtcNow < until;) await Task.Delay(500, cts.Token);
        Assert.Equal(2, Naives()); Assert.True(await call.SpeaksAsync(5, cts.Token), "the call ended with the first client\n" + Lines()); await Page();

        // a server that was silent and answers again: both ways are renewed
        Assert.True(await svc.RenewServerConnectionAsync(TimeSpan.FromSeconds(10), cts.Token), Lines()); using (var next = await Call.StartAsync(svc.SocksPort, cts.Token)) Assert.True(await next.SpeaksAsync(15, cts.Token), "no call after the renewal\n" + Lines());
        Assert.True(await svc.PauseServerDialsAsync(), Lines()); using (var held = await Call.StartAsync(svc.SocksPort, cts.Token)) Assert.False(await held.SpeaksAsync(3, cts.Token), "packets reached a server that is left alone\n" + Lines());
        Assert.True(await svc.ResumeServerDialsAsync(cts.Token)); using (var next = await Call.StartAsync(svc.SocksPort, cts.Token)) Assert.True(await next.SpeaksAsync(15, cts.Token), "no call after the pause\n" + Lines()); await Page();

        // the client of the packets dies: the session stays, packets go with the rest
        Clients().Where(p => p.StartTime > DateTime.Now.AddMinutes(-5)).OrderBy(p => p.StartTime).First().Kill();
        for (int i = 0; i < 50 && Naives() > 1; i++) await Task.Delay(100, cts.Token);
        using (var next = await Call.StartAsync(svc.SocksPort, cts.Token)) Assert.True(await next.SpeaksAsync(15, cts.Token), "no call without the client of its own\n" + Lines());
        await Page(); Assert.Equal(LinkState.On, svc.State);
        // the session has moved to the second place once, and the core remembers it: the next one begins at the first
        await svc.DisconnectAsync(); await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); await Page(); using (var next = await Call.StartAsync(svc.SocksPort, cts.Token)) Assert.True(await next.SpeaksAsync(15, cts.Token), "no call in the next session\n" + Lines());
        double[] all; lock (call.Delays) all = call.Delays.Order().ToArray(); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"naive call: {all.Length} answers, median {all[all.Length / 2]:0} ms, 95 % {all[all.Length * 95 / 100]:0} ms\n");
        await svc.DisconnectAsync(); await Task.Delay(500); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir));
    }

    /// Three downloads at full speed beside a call: the packets have a connection of their own, so none is lost and none waits behind the files (1 % of loss beside a shared connection was 2.4-5.9 s, 2026-12-29).
    [RealNaiveCallFact]
    public async Task A_call_beside_downloads_at_full_speed_loses_nothing_and_does_not_wait()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-callload-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()); using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(), TakesPackets = _ => true }; await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token);
        async Task<(int Sent, int Heard, double Median, double P95)> TalkAsync() { using var call = await Call.StartAsync(svc.SocksPort, cts.Token); Assert.True(await call.SpeaksAsync(15, cts.Token), "no answer to a packet"); await Task.Delay(20_000, cts.Token); call.Mute(); await Task.Delay(2_000, cts.Token); int sent = call.Sent; double[] all; lock (call.Delays) all = call.Delays.Order().ToArray(); return (sent, all.Length, all[all.Length / 2], all[all.Length * 95 / 100]); }
        var alone = await TalkAsync(); long came = 0; using var stop = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        var downloads = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }); var b = new byte[1 << 18];
            while (!stop.IsCancellationRequested) try { await using var s = await http.GetStreamAsync("https://dl.google.com/android/repository/commandlinetools-linux-11076708_latest.zip", stop.Token); for (int n; (n = await s.ReadAsync(b, stop.Token)) > 0;) Interlocked.Add(ref came, n); } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { }
        })).ToArray();
        await Task.Delay(4_000, cts.Token); long before = Interlocked.Read(ref came); var clock = Stopwatch.StartNew(); var beside = await TalkAsync(); double speed = (Interlocked.Read(ref came) - before) * 8e-6 / clock.Elapsed.TotalSeconds; stop.Cancel(); await Task.WhenAll(downloads);
        var said = $"naive call beside downloads: alone {alone.Heard} of {alone.Sent}, median {alone.Median:0} ms, 95 % {alone.P95:0} ms; beside {speed:0.0} Mbit/s {beside.Heard} of {beside.Sent}, median {beside.Median:0} ms, 95 % {beside.P95:0} ms"; File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), said + "\n");
        Assert.True(speed > 5, "the downloads did not go on, nothing is proven: " + said); Assert.True(beside.Heard >= beside.Sent * 0.95 && beside.Median < alone.Median + 150, said);
        await svc.DisconnectAsync();
    }
}
