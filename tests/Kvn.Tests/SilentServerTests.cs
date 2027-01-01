using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Outage;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;

namespace Kvn.Tests;

/// Owner 2026-12-22, after an unpaid server died under a working connection and the app dialled it ~1200 times a minute: «программа должна не спамить при таких случаях, а отправлять отчёт». The REAL key, the real cores and the real
/// server; only the way to the server passes this machine's own address, where the test can cut it (a connection is accepted and stays without a byte, which is what the dead line did) and give it back.
[Collection("RealCores")]
public class SilentServerTests
{
    internal sealed class CuttableWay : IDisposable
    {
        readonly TcpListener _l; readonly string _server; readonly int _port; readonly List<IDisposable> _held = new(); readonly CancellationTokenSource _cts = new(); int _accepted; volatile bool _open = true; public Action? Knock;
        public int Accepted => Volatile.Read(ref _accepted);
        public CuttableWay(IPAddress here, string server, int port)
        {
            _server = server; _port = port; _l = new TcpListener(here, port); _l.Start(512);
            _ = Task.Run(async () => { try { while (!_cts.IsCancellationRequested) { var c = await _l.AcceptTcpClientAsync(_cts.Token); Interlocked.Increment(ref _accepted); if (!_open) Knock?.Invoke(); lock (_held) _held.Add(c); if (_open) _ = PipeAsync(c); } } catch (Exception) { } });
        }
        async Task PipeAsync(TcpClient inbound)
        {
            var outbound = new TcpClient(); lock (_held) _held.Add(outbound);
            try { await outbound.ConnectAsync(_server, _port, _cts.Token); var a = inbound.GetStream(); var b = outbound.GetStream(); int born = Volatile.Read(ref _frozenBefore); await Task.WhenAny(CopyAsync(a, b, born), CopyAsync(b, a, born)); } catch (Exception) { }
            finally { inbound.Dispose(); outbound.Dispose(); }
        }
        /// The open connections go dead: what is sent vanishes, nothing comes back, nobody closes anything. New ones work (2026-12-27).
        public void Freeze() => Interlocked.Increment(ref _frozenBefore);
        int _frozenBefore; const int Buffer = 65536;
        async Task CopyAsync(NetworkStream from, NetworkStream to, int born)
        {
            var b = new byte[Buffer]; int n;
            while ((n = await from.ReadAsync(b, _cts.Token)) > 0) if (Volatile.Read(ref _frozenBefore) == born) await to.WriteAsync(b.AsMemory(0, n), _cts.Token);
        }
        public void Cut() { _open = false; Drop(); }
        public void Restore() { _open = true; Drop(); }
        void Drop() { lock (_held) { foreach (var c in _held) c.Dispose(); _held.Clear(); } }
        public void Dispose() { _cts.Cancel(); _l.Stop(); Drop(); }
    }

    /// An address this machine really has: the name of a container may resolve to one of its host.
    static IPAddress MyAddress() => System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus is System.Net.NetworkInformation.OperationalStatus.Up or System.Net.NetworkInformation.OperationalStatus.Unknown)
        .OrderBy(n => n.GetIPProperties().GatewayAddresses.Count == 0).SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));

    [RealNaiveFact]
    public Task A_NaiveProxy_server_that_dies_under_a_working_connection_is_left_alone_told_once_and_taken_back_without_a_reconnect() => Outage(lib => lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()));

    /// The same for Xray: a real VLESS server of the recorded subscription; its pool holds every server of that subscription, as in the app.
    [RealCoreFact]
    public Task A_VLESS_server_that_dies_under_a_working_connection_is_left_alone_told_once_and_taken_back_without_a_reconnect() => Outage(lib =>
    {
        using (var srv = new RealBodyServer(RealData.Body("vless"))) lib.AddSubscriptionAsync("vless", srv.Url).GetAwaiter().GetResult();
        return lib.State.Servers.First(s => s.Scheme == "vless");
    }, viaLink: true);

    /// The owner's phone, 2026-12-27: every request of NaiveProxy lives in one connection, it went dead under 4 MB/s and the line looked dead for good, while the server took new connections. The real key, client and server.
    [RealNaiveFact]
    public async Task A_stuck_NaiveProxy_connection_is_replaced_on_the_same_server_and_nobody_is_told_that_it_is_silent()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-stuck-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim());
        var real = (await new BootstrapDns().ResolveAsync(server.Server)).Addresses.First(a => !a.Contains(':'));
        var here = MyAddress();
        using var way = new CuttableWay(here, real, server.Port);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(null, (_, _, _, _) => Task.FromResult(new HashSet<string> { here.ToString() })) };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings { AutoSwitch = false }) { NetworkPoll = TimeSpan.FromMinutes(5) };
        var clock = System.Diagnostics.Stopwatch.StartNew(); var log = new List<string>(); void Note(string l) { lock (log) log.Add($"{clock.Elapsed.TotalSeconds,6:0.0} {l}"); } string Lines() { lock (log) return string.Join(Environment.NewLine, log); }
        int silences = 0, answered = 0; sup.Log += Note; svc.StateChanged += s => Note("state " + s); sup.SilenceChanged += s => { if (s is not null) Interlocked.Increment(ref silences); }; sup.LineAnswered += _ => Interlocked.Increment(ref answered);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        await sup.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token);
        async Task<bool> Page(double seconds) { using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(seconds) }; try { using var r = await http.GetAsync("https://www.gstatic.com/generate_204"); return (int)r.StatusCode == 204; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; } }
        Assert.True(await Page(20), "no page before\n" + Lines());
        while (Volatile.Read(ref answered) == 0 || clock.Elapsed < TimeSpan.FromSeconds(65)) await Task.Delay(200, cts.Token);   // a settled line: the first minute has rules of its own
        way.Freeze(); var frozen = clock.Elapsed; Note("frozen"); Assert.False(await Page(5), "the dead connection answered: the test does not reproduce the case");
        bool back = false; while (!back && clock.Elapsed < frozen + TimeSpan.FromSeconds(60)) back = await Page(5);
        var took = clock.Elapsed - frozen; Note($"back after {took.TotalSeconds:0.0} s");
        Assert.True(back, "the line did not come back\n" + Lines()); Assert.True(took < TimeSpan.FromSeconds(40), Lines()); Assert.Equal(0, silences); Assert.False(svc.ServerDialsPaused);
        lock (log) { Assert.Equal(1, log.Count(l => l.EndsWith("state On"))); Assert.Contains(log, l => l.Contains("застрявшее соединение заменено")); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"stuck naive connection: back after {took.TotalSeconds:0.0} s\n" + Lines() + "\n");
        await sup.DisconnectAsync();
    }

    /// What happened to people on 1.0.29-1.0.32: the front of the tunnel leads to a loopback port where nobody listens, and the server is well. The report says it is our own trouble, and the connection starts again by itself with the same server.
    [RealNaiveFact]
    public async Task A_front_that_leads_nowhere_is_our_own_trouble_and_the_connection_starts_again()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-local-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns() };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings(FreshWindowSeconds: 15)) { NetworkPoll = TimeSpan.FromMinutes(5) }; var log = new List<string>(); void Add(string l) { lock (log) log.Add($"{DateTime.UtcNow:HH:mm:ss} {l}"); } sup.Log += Add; svc.Log += e => Add(e.Text); string Lines() { lock (log) return string.Join(Environment.NewLine, log.TakeLast(40)); }
        var told = new List<ConnectionSupervisor.ServerSilence>(); sup.SilenceChanged += s => { if (s is not null) lock (told) told.Add(s); }; int ups = 0; svc.StateChanged += s => { if (s == LinkState.On) Interlocked.Increment(ref ups); };
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); await sup.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token); await Task.Delay(TimeSpan.FromSeconds(18), cts.Token); Assert.Equal(true, await svc.ClientAnswersAsync(TimeSpan.FromSeconds(8), cts.Token));
        await ConnectionSession.SelectOutboundAsync(svc.ClashApiPort, "proxy", Kvn.Runtime.NaiveTwin.Tags[1], cts.Token);
        for (var until = DateTime.UtcNow.AddSeconds(100); DateTime.UtcNow < until && Volatile.Read(ref ups) < 2;) await Task.Delay(300, cts.Token); Assert.True(ups == 2 && svc.Current?.Id == server.Id, Lines());
        ConnectionSupervisor.ServerSilence said; lock (told) said = Assert.Single(told); Assert.True(said.Local, said.Code); using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(20) };
        using var page = await http.GetAsync("https://www.gstatic.com/generate_204", cts.Token); Assert.Equal(204, (int)page.StatusCode); await sup.DisconnectAsync();
    }

    /// The second case of 2026-12-27: an old download goes on, new requests get nothing. They get a second client and a connection of their own, the download ends whole, the first client goes by itself, the session is the same. Real key, client and server.
    [RealNaiveFact]
    public async Task New_requests_get_a_connection_beside_a_running_download()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-beside-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim());
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns() }; var log = new List<string>(); svc.Log += e => { lock (log) log.Add(e.Text); }; string Lines() { lock (log) return string.Join(Environment.NewLine, log.TakeLast(30)); }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); Assert.True(svc.CanOpenBeside);
        HttpClient Client() => new(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(120) };
        async Task Page() { using var http = Client(); using var r = await http.GetAsync("https://www.gstatic.com/generate_204", cts.Token); Assert.Equal(204, (int)r.StatusCode); }
        await Page();
        using var slow = Client(); using var answer = await slow.GetAsync("https://proof.ovh.net/files/10Mb.dat", HttpCompletionOption.ResponseHeadersRead, cts.Token); long size = answer.Content.Headers.ContentLength!.Value, got = 0; using var body = await answer.Content.ReadAsStreamAsync(cts.Token); var buffer = new byte[32768]; int n;
        while (got < size / 4 && (n = await body.ReadAsync(buffer, cts.Token)) > 0) got += n;
        int Naives() => System.Diagnostics.Process.GetProcessesByName("naive").Length + System.Diagnostics.Process.GetProcessesByName("naive.exe").Length /* a run on Linux */; int one = Naives();
        Assert.True(await svc.OpenBesideAsync(cts.Token), Lines()); Assert.Equal(one + 1, Naives());
        await Page(); await Page();
        while ((n = await body.ReadAsync(buffer, cts.Token)) > 0) { got += n; await Task.Delay(1, cts.Token); }
        Assert.Equal(size, got); Assert.Equal(LinkState.On, svc.State);
        for (var until = DateTime.UtcNow.AddSeconds(50); Naives() > one && DateTime.UtcNow < until;) await Task.Delay(500, cts.Token);
        Assert.Equal(one, Naives()); await Page(); Assert.Equal(LinkState.On, svc.State);
        Assert.True(await svc.OpenBesideAsync(cts.Token), "the first place is free again\n" + Lines()); await Page();   // and back
        // a session that ended on the second place: the core remembers the choice on the disk, and the next session sent every request to a place where nobody listens (2026-12-29)
        Assert.True(await svc.OpenBesideAsync(cts.Token), Lines()); await Page(); await svc.DisconnectAsync(); await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); await Page();
        await svc.DisconnectAsync(); await Task.Delay(500); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir));
    }

    static string? OtherNaiveKey => Environment.GetEnvironmentVariable("KVN_TEST_NAIVE_KEY2") is { Length: > 0 } f && File.Exists(f) ? File.ReadAllText(f).Trim() : RealNaiveSlotFactAttribute.KeyFiles.Count > 1 ? RealNaiveSlotFactAttribute.KeyText(1) : null;

    /// Owner 2026-12-31: a live connection is never cut by us. The server of a NaiveProxy line restarts soon: the new connections leave through another real server, a download that began on the first one ends whole, the first client goes when it has nothing to carry.
    [RealNaiveFact] public Task The_new_connections_go_to_another_naive_server_and_the_open_ones_stay() => Moves(TunnelMode.Proxy);
    /// The same under the TUN: the address of the other server is not among those the running TUN leaves alone.
    [RealTunFact] public Task The_same_move_under_the_TUN() => Moves(TunnelMode.Tun);

    static async Task Moves(TunnelMode mode)
    {
        Assert.True(OtherNaiveKey is not null, "a second real NaiveProxy key is needed"); var d = Path.Combine(Path.GetTempPath(), "kvn-move-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var first = lib.AddLink(RealCoreTests.NaiveKeyFile is { } own ? File.ReadAllText(own).Trim() : RealNaiveSlotFactAttribute.KeyText(0)); var second = lib.AddLink(OtherNaiveKey!);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(), HotNaive = () => lib.State.Servers.ToList() }; var log = new List<string>(); svc.Log += e => { lock (log) log.Add(e.Text); }; string Lines() { lock (log) return string.Join(Environment.NewLine, log.TakeLast(30)); }
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5)); await svc.ConnectAsync(first, mode, cts.Token); OwnTraffic.TunNow = () => svc.TunInterface;   // as the program does
        HttpClient Client() => new(mode == TunnelMode.Tun ? new HttpClientHandler { UseProxy = false } : new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(120) };
        async Task<string> Exit() { for (int i = 0; ; i++) try { using var http = Client(); var said = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace", cts.Token); return said.Split('\n').First(l => l.StartsWith("ip=")); } catch (Exception e) when (i < 4 && e is HttpRequestException or TaskCanceledException && !cts.IsCancellationRequested) { await Task.Delay(1000, cts.Token); } }
        var before = await Exit(); Assert.Contains(second.Id, svc.HotIds);
        using var slow = Client(); using var answer = await slow.GetAsync("https://proof.ovh.net/files/10Mb.dat", HttpCompletionOption.ResponseHeadersRead, cts.Token); long size = answer.Content.Headers.ContentLength!.Value, got = 0; using var body = await answer.Content.ReadAsStreamAsync(cts.Token); var buffer = new byte[32768]; int n;
        while (got < size / 4 && (n = await body.ReadAsync(buffer, cts.Token)) > 0) got += n;
        int Naives() => System.Diagnostics.Process.GetProcessesByName("naive").Length + System.Diagnostics.Process.GetProcessesByName("naive.exe").Length; int one = Naives(); var clock = System.Diagnostics.Stopwatch.StartNew();
        bool did = await svc.TrySwitchAsync(second, cts.Token, keepOpen: true); lock (log) File.WriteAllLines(Path.Combine(Path.GetTempPath(), $"kvn-move-{mode}.log"), log);
        Assert.True(did, Lines()); long took = clock.ElapsedMilliseconds; Assert.Equal(one + 1, Naives()); Assert.Equal(second.Id, svc.Current?.Id);
        Assert.False(before == await Exit(), "the new connections still leave through the first server\n" + Lines());   // the addresses themselves are not written down
        await Task.Delay(TimeSpan.FromSeconds(40), cts.Token);   // nobody reads the download for longer than the quiet half minute after which a second place to the SAME server is closed
        while ((n = await body.ReadAsync(buffer, cts.Token)) > 0) got += n;
        Assert.Equal(size, got); Assert.Equal(LinkState.On, svc.State);
        if (mode == TunnelMode.Tun)
        {   // the connections of the other programs of this computer live on through the client of the first server as long as they need it
            Assert.NotEqual(before, await Exit()); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"naive move ({mode}): {took} ms, the download ended whole\n"); await svc.DisconnectAsync(); await Task.Delay(500); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir)); return;
        }
        slow.Dispose(); for (var until = DateTime.UtcNow.AddSeconds(50); Naives() > one && DateTime.UtcNow < until;) await Task.Delay(500, cts.Token);
        Assert.Equal(one, Naives()); Assert.NotEqual(before, await Exit()); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"naive move ({mode}): {took} ms, the download ended whole\n");
        Assert.True(await svc.TrySwitchAsync(first, cts.Token, keepOpen: true), "and back\n" + Lines()); Assert.Equal(before, await Exit());
        await svc.DisconnectAsync(); await Task.Delay(500); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir));
    }

    static async Task Outage(Func<Library, StoredServer> pick, bool viaLink = false)
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-silent-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = pick(lib);
        var real = (await new BootstrapDns().ResolveAsync(server.Server)).Addresses.First(a => !a.Contains(':'));
        var here = MyAddress();
        using var way = new CuttableWay(here, real, server.Port);
        if (viaLink) server = lib.AddLink(System.Text.RegularExpressions.Regex.Replace(server.Link, @"@[^:/?#]+:", $"@{here}:"));   // Xray takes the address from the link; the name of the TLS handshake stays the server's own
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(null, (_, _, _, _) => Task.FromResult(new HashSet<string> { here.ToString() })) };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings { AutoSwitch = false }) { NetworkPoll = TimeSpan.FromMinutes(5) };   // the owner's own switches: «Менять мёртвый сервер» off
        var clock = System.Diagnostics.Stopwatch.StartNew(); var log = new List<string>(); void Note(string l) { lock (log) log.Add($"{clock.Elapsed.TotalSeconds,6:0.0} {l}"); } string Lines() { lock (log) return string.Join(Environment.NewLine, log); }
        sup.Log += Note; svc.StateChanged += s => Note("state " + s); var silences = new List<ConnectionSupervisor.ServerSilence?>(); sup.SilenceChanged += s => { lock (silences) silences.Add(s); Note(s is null ? "silence over" : $"silence: {s.Check}, {s.Down.TotalSeconds:0} s"); };
        int answered = 0; sup.LineAnswered += _ => { Interlocked.Increment(ref answered); Note("answered"); };
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        await sup.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(LinkState.On, svc.State);        async Task<bool> Page() { using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(15) }; try { return (await http.GetStringAsync("http://example.com/", cts.Token)).Contains("Example Domain"); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; } }
        Assert.True(await Page(), "no page before the cut\n" + Lines());
        Assert.True(way.Accepted > 0, "the page did not come through the cuttable way");   // Xray opens its first connection with the first request
        // a request of the app itself has to come back once: only then is the silence «stopped answering» and not «never answered» (report field `phase`)
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && Volatile.Read(ref answered) == 0) await Task.Delay(200, cts.Token); Assert.True(answered > 0, "the app's own check never passed before the cut\n" + Lines());
        // the programs of a PC: they ask again and again whatever happens
        using var stopPrograms = new CancellationTokenSource(); int asked = 0;
        var programs = Enumerable.Range(0, 12).Select(_ => Task.Run(async () => { while (!stopPrograms.IsCancellationRequested) { Interlocked.Increment(ref asked); await Page(); await Task.Delay(100); } })).ToArray();
        way.Knock = () => Note("a connection to the silent server"); int atCut = way.Accepted; way.Cut(); Note("cut");
        while (clock.Elapsed < TimeSpan.FromSeconds(120) && sup.Silence is null) await Task.Delay(200, cts.Token);
        Assert.True(sup.Silence is not null, "the silence was not noticed\n" + Lines()); Assert.Equal(ServerCheck.NoHandshake, sup.Silence!.Check); Assert.True(svc.ServerDialsPaused);
        int storm = way.Accepted - atCut, quietFrom = way.Accepted, askedFrom = Volatile.Read(ref asked); Note($"dials before the pause: {storm}");
        await Task.Delay(TimeSpan.FromSeconds(45), cts.Token);
        int quiet = way.Accepted - quietFrom, askedQuiet = Volatile.Read(ref asked) - askedFrom; Note($"dials in 45 s of the pause: {quiet}, requests of the programs meanwhile: {askedQuiet}");
        Assert.True(quiet <= (viaLink ? 6 : 3) /* an XHTTP line shares one connection and dials about once in 6 s by itself; what it accepted before the pause fades out within it */, $"{quiet} dials to a silent server in 45 s\n" + Lines()); Assert.True(askedQuiet > quiet * 5, "the programs did not ask, nothing is proven"); Assert.Equal(LinkState.On, svc.State);
        way.Restore(); var restored = clock.Elapsed; Note("restored");
        while (clock.Elapsed < restored + TimeSpan.FromSeconds(90) && sup.Silence is not null) await Task.Delay(200, cts.Token);
        Assert.True(sup.Silence is null, "the server answers again and the app did not notice\n" + Lines()); Assert.False(svc.ServerDialsPaused); var back = clock.Elapsed - restored;
        stopPrograms.Cancel(); await Task.WhenAll(programs); Assert.True(await Page(), "no page after the return\n" + Lines());
        lock (silences) { Assert.Equal(2, silences.Count); Assert.False(silences[0]!.Leaving); Assert.True(silences[0]!.Answered); Assert.Null(silences[1]); }
        lock (log) Assert.Equal(1, log.Count(l => l.EndsWith("state On")));   // the same session all the way: no reconnect
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"silent {server.Scheme} server: {storm} dials before the pause, {quiet} in 45 s of it ({askedQuiet} requests of programs), back {back.TotalSeconds:0} s after the server\n" + Lines() + "\n");
        await sup.DisconnectAsync(); await Task.Delay(500); Assert.Equal(0, RealCoreTests.CoreProcessesRunning(RealCoreFactAttribute.CoreDir));
    }
}
