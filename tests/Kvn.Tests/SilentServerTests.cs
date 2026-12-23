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
            try { await outbound.ConnectAsync(_server, _port, _cts.Token); var a = inbound.GetStream(); var b = outbound.GetStream(); await Task.WhenAny(a.CopyToAsync(b, _cts.Token), b.CopyToAsync(a, _cts.Token)); } catch (Exception) { }
            finally { inbound.Dispose(); outbound.Dispose(); }
        }
        public void Cut() { _open = false; Drop(); }
        public void Restore() { _open = true; Drop(); }
        void Drop() { lock (_held) { foreach (var c in _held) c.Dispose(); _held.Clear(); } }
        public void Dispose() { _cts.Cancel(); _l.Stop(); Drop(); }
    }

    [RealNaiveFact]
    public Task A_NaiveProxy_server_that_dies_under_a_working_connection_is_left_alone_told_once_and_taken_back_without_a_reconnect() => Outage(lib => lib.AddLink(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()));

    /// The same for Xray: a real VLESS server of the recorded subscription; its pool holds every server of that subscription, as in the app.
    [RealCoreFact]
    public Task A_VLESS_server_that_dies_under_a_working_connection_is_left_alone_told_once_and_taken_back_without_a_reconnect() => Outage(lib =>
    {
        using (var srv = new RealBodyServer(RealData.Body("vless"))) lib.AddSubscriptionAsync("vless", srv.Url).GetAwaiter().GetResult();
        return lib.State.Servers.First(s => s.Scheme == "vless");
    }, viaLink: true);

    static async Task Outage(Func<Library, StoredServer> pick, bool viaLink = false)
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-silent-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = pick(lib);
        var real = (await new BootstrapDns().ResolveAsync(server.Server)).Addresses.First(a => !a.Contains(':'));
        var here = Dns.GetHostAddresses(Dns.GetHostName()).First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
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
