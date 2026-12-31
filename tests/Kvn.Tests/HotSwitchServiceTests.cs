using System.Diagnostics;
using System.Net;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The hot switch as the app uses it: the service on real cores and real loopback Xray servers (the library's own link import, the planner on the real template, the real front). The supervisor asks the service
/// to switch; the answer "true" means nothing was restarted, "false" means the caller must reconnect.
[Collection("RealCores")]
public class HotSwitchServiceTests
{
    static AppPaths TempPaths(string core) { var d = Path.Combine(Path.GetTempPath(), "kvn-hot-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = core }; }

    [RealCoreFact]
    public async Task Service_switches_between_Xray_pool_servers_without_restart_and_refuses_what_is_not_in_the_pool()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var uuid0 = Guid.NewGuid().ToString(); var uuid1 = Guid.NewGuid().ToString(); int[] ports = { 18395, 18396 };
        var servers = new[] { XrayPoolTests.StartServer(bundle, paths.DataDirectory, ports[0], uuid0), XrayPoolTests.StartServer(bundle, paths.DataDirectory, ports[1], uuid1) };
        try
        {
            await Task.Delay(1500);
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            var s0 = lib.AddLink($"vless://{uuid0}@127.0.0.1:{ports[0]}?type=tcp&security=none&encryption=none#hot-0"); var s1 = lib.AddLink($"vless://{uuid1}@127.0.0.1:{ports[1]}?type=tcp&security=none&encryption=none#hot-1");
            var outsider = lib.AddLink("ss://" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("chacha20-ietf-poly1305:pw")) + "@127.0.0.1:18399#outsider");   // sing-box owns it: not a member of the Xray pool
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers }; var log = new List<string>(); svc.Log += e => { lock (log) log.Add($"{e.Kind}: {e.Text}"); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            Assert.False(await svc.TrySwitchAsync(s1, cts.Token), "nothing is running: nothing to switch");
            await svc.ConnectAsync(s0, TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.True(await XrayPoolTests.Fetch(http, "a", 25));
            var before = Process.GetProcessesByName("xray").Concat(Process.GetProcessesByName("sing-box")).Select(p => p.Id).ToHashSet();

            servers[0].Kill(true); await Task.Delay(500);
            Assert.False(await XrayPoolTests.Fetch(http, "dead", 4), "the pinned server is dead");
            Assert.False(await svc.TrySwitchAsync(outsider, cts.Token), "a server of another core is not in the Xray pool: the caller reconnects");
            Assert.True(await svc.TrySwitchAsync(s1, cts.Token)); Assert.Equal(s1.Id, svc.Current!.Id);
            for (int i = 0; i < 3; i++) Assert.True(await XrayPoolTests.Fetch(http, "b" + i, 15), $"connection {i} after the switch");
            var newcomers = await XrayPoolTests.CoresStartedSince(before);
            Assert.True(newcomers.Count == 0, "a core was started by the switch: " + string.Join("; ", newcomers));

            // and back: the relays alternate, the balancer is pinned again
            servers[0] = XrayPoolTests.StartServer(bundle, paths.DataDirectory, ports[0], uuid0); servers[1].Kill(true); await Task.Delay(1500);
            Assert.True(await svc.TrySwitchAsync(s0, cts.Token)); Assert.Equal(s0.Id, svc.Current!.Id);
            for (int i = 0; i < 3; i++) Assert.True(await XrayPoolTests.Fetch(http, "c" + i, 15), $"connection {i} after the switch back");
            await svc.DisconnectAsync();
        }
        finally { foreach (var s in servers) { try { if (!s.HasExited) s.Kill(true); } catch (InvalidOperationException) { } } try { Directory.Delete(paths.AppDirectory, true); } catch (IOException) { } }
    }

    /// The real subscription as the app builds it: EVERY Xray server of the library is in the pool of one Xray core (real VLESS servers, real Reality settings), the first is pinned and carries a real page, a hot switch to
    /// another one is accepted without a restart, and switching back to the first still carries a page. Counts only; the servers themselves are never printed.
    [RealCoreFact]
    public async Task Real_subscription_loaded_as_one_Xray_pool_connects_pins_and_switches_hot()
    {
        var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        try
        {
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("t", srv.Url);
            var vless = lib.State.Servers.Where(x => Kvn.Domain.ProtocolOwner.Of(x.ToImported().Info) == Kvn.Domain.ProtocolCore.Xray).ToList(); Assert.True(vless.Count >= 3, $"the real subscription holds {vless.Count} Xray servers");
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            await svc.ConnectAsync(vless[0], TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.True(await XrayPoolTests.Fetch(http, "real-a", 25), "a real page through the pinned first real server");
            var before = Process.GetProcessesByName("xray").Concat(Process.GetProcessesByName("sing-box")).Select(p => p.Id).ToHashSet();
            Assert.True(await svc.TrySwitchAsync(vless[1], cts.Token), "the hot switch to another real server of the pool"); Assert.Equal(vless[1].Id, svc.Current!.Id);
            Assert.True(await svc.TrySwitchAsync(vless[0], cts.Token)); Assert.Equal(vless[0].Id, svc.Current!.Id);
            for (int i = 0; i < 3; i++) Assert.True(await XrayPoolTests.Fetch(http, "real-back" + i, 25), $"real page {i} after switching away and back");
            var newcomers = await XrayPoolTests.CoresStartedSince(before); Assert.True(newcomers.Count == 0, "a core was started by the switch: " + string.Join("; ", newcomers));
            await svc.DisconnectAsync();
        }
        finally { try { Directory.Delete(paths.AppDirectory, true); } catch (IOException) { } }
    }

    /// Owner 2026-12-31: a live connection is never cut by us. The session began on a server with IPv6 and moves to one without it: nothing is started again, a download goes on, the programs get no AAAA and public IPv6 is refused at once; and back. The person's own
    /// choice of both families never asks for it. The servers and the file are on this computer, the core, the template and the switch are the real ones.
    [RealCoreFact]
    public async Task A_move_to_a_server_without_IPv6_restarts_nothing_and_cuts_nothing()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var uuid = Guid.NewGuid().ToString(); var servers = new[] { XrayPoolTests.StartServer(bundle, paths.DataDirectory, 18431, uuid), XrayPoolTests.StartServer(bundle, paths.DataDirectory, 18432, uuid) };
        try
        {
            await Task.Delay(1500); var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            var both = lib.AddLink($"vless://{uuid}@127.0.0.1:18431?type=tcp&security=none&encryption=none#six"); var four = lib.AddLink($"vless://{uuid}@127.0.0.1:18432?type=tcp&security=none&encryption=none#four"); var log = new List<string>(); string Lines() { lock (log) return string.Join(Environment.NewLine, log.TakeLast(30)); }
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers, RowHasIpv6 = s => s.Id == both.Id, UplinkHasIpv6 = () => true }; svc.Log += e => { lock (log) log.Add(e.Text); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150)); await svc.ConnectAsync(both, TunnelMode.Proxy, cts.Token);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(100) };
            using var answer = await http.GetAsync("http://ipv4.download.thinkbroadband.com/20MB.zip", HttpCompletionOption.ResponseHeadersRead, cts.Token); long size = answer.Content.Headers.ContentLength!.Value, got = 0; using var body = await answer.Content.ReadAsStreamAsync(cts.Token); var buffer = new byte[8192]; int n;
            while (got < size / 40 && (n = await body.ReadAsync(buffer, cts.Token)) > 0) got += n;
            Assert.True(await Aaaa(svc.SocksPort) > 0, "a session with both families gives the programs IPv6 addresses\n" + Lines()); Assert.True(await Six(svc.SocksPort), "public IPv6 is refused before the move");
            var before = Process.GetProcessesByName("xray").Concat(Process.GetProcessesByName("sing-box")).Select(p => p.Id).ToHashSet();
            Assert.True(await svc.TrySwitchAsync(four, cts.Token, keepOpen: true), "the move is refused: the caller would start the core again\n" + Lines()); Assert.Equal(four.Id, svc.Current!.Id);
            Assert.Equal(0, await Aaaa(svc.SocksPort)); var clock = Stopwatch.StartNew(); Assert.False(await Six(svc.SocksPort), "public IPv6 is not refused"); Assert.True(clock.ElapsedMilliseconds < 1500, $"refused after {clock.ElapsedMilliseconds} ms");
            while ((n = await body.ReadAsync(buffer, cts.Token)) > 0) got += n; Assert.Equal(size, got);
            Assert.True(await svc.TrySwitchAsync(both, cts.Token, keepOpen: true)); Assert.True(await Aaaa(svc.SocksPort) > 0, "and both families again\n" + Lines());
            var newcomers = await XrayPoolTests.CoresStartedSince(before); Assert.True(newcomers.Count == 0, "a core was started by the move: " + string.Join("; ", newcomers));
            // the core remembers its mode on the disk: the next session must not begin in it
            Assert.True(await svc.TrySwitchAsync(four, cts.Token)); await svc.DisconnectAsync(); await svc.ConnectAsync(both, TunnelMode.Proxy, cts.Token); Assert.True(await Aaaa(svc.SocksPort) > 0, "the mode of the last session came back\n" + Lines()); await svc.DisconnectAsync();
        }
        finally { foreach (var s in servers) { try { if (!s.HasExited) s.Kill(true); } catch (InvalidOperationException) { } } try { Directory.Delete(paths.AppDirectory, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// How many IPv6 addresses the DNS of the core gives for a name that has them: the question of a program, as UDP through the SOCKS port to a public resolver, where the core takes it over.
    static async Task<int> Aaaa(int socksPort)
    {
        using var tcp = new System.Net.Sockets.TcpClient(); await tcp.ConnectAsync(IPAddress.Loopback, socksPort); var s = tcp.GetStream(); var b = new byte[600]; await s.WriteAsync(new byte[] { 5, 1, 0 }); await s.ReadExactlyAsync(b.AsMemory(0, 2)); await s.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }); await s.ReadExactlyAsync(b.AsMemory(0, 10)); int port = b[8] << 8 | b[9];
        var q = new List<byte> { 0, 0, 0, 1, 8, 8, 8, 8, 0, 53, 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; foreach (var label in "www.cloudflare.com".Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); } q.AddRange(new byte[] { 0, 0, 28, 0, 1 });
        using var udp = new System.Net.Sockets.UdpClient(System.Net.Sockets.AddressFamily.InterNetwork);
        for (int i = 0; ; i++)
        {
            await udp.SendAsync(q.ToArray(), q.Count, new IPEndPoint(IPAddress.Loopback, port)); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try { var r = (await udp.ReceiveAsync(limit.Token)).Buffer; return r[10 + 6] << 8 | r[10 + 7]; } catch (OperationCanceledException) when (i < 3) { }
        }
    }
    /// A program dials a public IPv6 address; the SOCKS answer of the core.
    static async Task<bool> Six(int socksPort)
    {
        using var tcp = new System.Net.Sockets.TcpClient(); await tcp.ConnectAsync(IPAddress.Loopback, socksPort); var s = tcp.GetStream(); var b = new byte[64]; await s.WriteAsync(new byte[] { 5, 1, 0 }); await s.ReadExactlyAsync(b.AsMemory(0, 2));
        await s.WriteAsync(new byte[] { 5, 1, 0, 4 }.Concat(IPAddress.Parse("2606:4700::6810:84e5").GetAddressBytes()).Concat(new byte[] { 1, 187 }).ToArray()); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try { await s.ReadExactlyAsync(b.AsMemory(0, 2), limit.Token); return b[1] == 0; } catch (Exception e) when (e is IOException or EndOfStreamException) { return false; }
    }

    /// The two measurements of the smart check on REAL cores: the control download through the running tunnel (a real file, at most 3 MiB, 6 s) and the speed of a candidate through a temporary core of its own; a dead
    /// candidate gives nothing. The decision logic itself is proven against Python; a really throttled server is not simulated here (unproven).
    [RealCoreFact]
    public async Task Real_control_measurement_and_candidate_measurement_give_real_speeds_and_a_dead_server_gives_nothing()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var uuid0 = Guid.NewGuid().ToString(); var uuid1 = Guid.NewGuid().ToString(); var servers = new[] { XrayPoolTests.StartServer(bundle, paths.DataDirectory, 18421, uuid0), XrayPoolTests.StartServer(bundle, paths.DataDirectory, 18422, uuid1) };
        try
        {
            await Task.Delay(1500);
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            var s0 = lib.AddLink($"vless://{uuid0}@127.0.0.1:18421?type=tcp&security=none&encryption=none#smart-0"); var s1 = lib.AddLink($"vless://{uuid1}@127.0.0.1:18422?type=tcp&security=none&encryption=none#smart-1"); var dead = lib.AddLink($"vless://{Guid.NewGuid()}@127.0.0.1:18429?type=tcp&security=none&encryption=none#smart-dead");
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await svc.ConnectAsync(s0, TunnelMode.Proxy, cts.Token);
            var control = await LatencyProbe.ControlSpeedAsync(svc.HttpPort, cts.Token); Assert.True(control is > 10_000, $"the control measurement through the tunnel: {control} B/s");
            var probe = new LatencyProbe(bundle, Path.Combine(paths.DataDirectory, "speedtest"), svc.Dns);
            var candidate = await probe.CandidateSpeedAsync(PlanNode.From(s1.ToImported(), s1.Id), cts.Token); Assert.True(candidate is > 10_000, $"the candidate through its own core: {candidate} B/s");
            var nothing = await probe.CandidateSpeedAsync(PlanNode.From(dead.ToImported(), dead.Id), cts.Token); Assert.Null(nothing);
            await svc.DisconnectAsync();
        }
        finally { foreach (var s in servers) { try { if (!s.HasExited) s.Kill(true); } catch (InvalidOperationException) { } } try { Directory.Delete(paths.AppDirectory, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }   // Windows may still hold the exe of a core that has just ended
    }
}
