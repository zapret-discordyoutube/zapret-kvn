using System.Diagnostics;
using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-19 «да»: a connect that failed while the PC had no working network is made again BY ITSELF once the network is back (on 2026-12-18 the owner's PC lost its network for a minute,
/// the manual reconnect failed, and the app never tried again). Proven with REAL cores and REAL official Hysteria servers started locally: the lost network is the servers being unreachable
/// (killed) while the supervisor's network verdict says «no network»; the network coming back is the same servers started again on the same ports with the verdict «network up».
/// The verdict itself is Windows' own NCSI answer (`NetworkConnectivity.InternetUp`), read for real in the last test.
[Collection("RealCores")]
public class WaitForNetworkTests
{
    /// A real Hysteria server that can be stopped and started again on the SAME port with the same key (the network going away and coming back).
    sealed class RestartableHysteria : IDisposable
    {
        Process? _p; readonly string _work, _config; public string Link { get; }
        readonly string _exe;
        public RestartableHysteria(CoreBundle bundle, string label)
        {
            _exe = bundle.Hysteria; _work = Path.Combine(Path.GetTempPath(), "kvn-wfn-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(_work);
            const string name = "wfn.kvn.test"; var password = Guid.NewGuid().ToString("N");
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, System.Security.Cryptography.HashAlgorithmName.SHA256);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
            File.WriteAllText(Path.Combine(_work, "cert.pem"), cert.ExportCertificatePem()); File.WriteAllText(Path.Combine(_work, "key.pem"), key.ExportPkcs8PrivateKeyPem());
            int port; using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0))) port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
            _config = Path.Combine(_work, "server.yaml");
            File.WriteAllText(_config, $"listen: 127.0.0.1:{port}\ntls:\n  cert: '{Path.Combine(_work, "cert.pem")}'\n  key: '{Path.Combine(_work, "key.pem")}'\nauth:\n  type: password\n  password: {password}\n");
            Link = $"hysteria2://{password}@127.0.0.1:{port}/?insecure=1&pinSHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData))}&sni={name}#{label}";
            Start();
        }
        public void Start()
        {
            _p = Process.Start(new ProcessStartInfo(_exe, $"server -c \"{_config}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
            Thread.Sleep(1500); Assert.False(_p.HasExited, "the real Hysteria server did not start");
        }
        public void Kill() { try { if (_p is { HasExited: false }) _p.Kill(true); } catch (InvalidOperationException) { } }
        public void Dispose() { Kill(); try { Directory.Delete(_work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    sealed class Rig : IAsyncDisposable
    {
        public RestartableHysteria A = null!, B = null!; public Library Lib = null!; public ConnectionService Svc = null!; public ConnectionSupervisor Sup = null!;
        public StoredServer SA = null!, SB = null!; public volatile bool NetUp = true; public readonly List<string> Log = new(), Switched = new(); public readonly List<bool> Waiting = new();
        public static Rig Make()
        {
            var r = new Rig(); var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var d = Path.Combine(Path.GetTempPath(), "kvn-wfnp-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
            var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
            r.A = new RestartableHysteria(bundle, "line-A"); r.B = new RestartableHysteria(bundle, "line-B");
            r.Lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); r.SA = r.Lib.AddLink(r.A.Link); r.SB = r.Lib.AddLink(r.B.Link);
            r.Svc = new ConnectionService(paths) { ApplySystemProxy = false };
            r.Sup = new ConnectionSupervisor(r.Svc, r.Lib, () => new SupervisorSettings()) { NetworkPoll = TimeSpan.FromMilliseconds(500), NetworkUp = () => r.NetUp, SameServerDelay = TimeSpan.FromMilliseconds(500) };
            r.Sup.Log += l => { lock (r.Log) r.Log.Add(l); }; r.Sup.Switched += (s, why) => { lock (r.Switched) r.Switched.Add(s.Name + " | " + why); }; r.Sup.WaitingChanged += w => { lock (r.Waiting) r.Waiting.Add(w); };
            return r;
        }
        public string Journal() { lock (Log) return string.Join("\n", Log); }
        public async Task<bool> Until(Func<bool> condition, TimeSpan limit) { var c = Stopwatch.StartNew(); while (c.Elapsed < limit) { if (condition()) return true; await Task.Delay(250); } return condition(); }
        public async ValueTask DisposeAsync() { try { await Sup.DisconnectAsync(); } catch { } Sup.Dispose(); await Svc.DisposeAsync(); A.Dispose(); B.Dispose(); }
    }

    /// The owner's night: the network is gone, the person's connect fails. The app keeps the wish, waits, and once the network is back connects to THE PERSON'S server by itself (not to the spare line the failed click went on to).
    [RealCoreFact]
    public async Task A_connect_that_failed_without_network_is_made_by_itself_once_the_network_is_back()
    {
        await using var r = Rig.Make();
        r.NetUp = false; r.A.Kill(); r.B.Kill();   // the PC's network is gone: no server can be reached
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
            await Assert.ThrowsAnyAsync<Exception>(() => r.Sup.ConnectAsync(r.SA, TunnelMode.Proxy, manual: true, ct: cts.Token));
        Assert.True(r.Sup.WaitingForNetwork, "after a failed connect without network the app must wait for the network:\n" + r.Journal());
        Assert.True(r.Sup.Desired); Assert.Equal(LinkState.Off, r.Svc.State);
        await Task.Delay(3000); Assert.Equal(LinkState.Off, r.Svc.State);   // while there is no network nothing is dialled again and again (the safety retry is minutes away)

        r.A.Start(); r.B.Start(); r.NetUp = true;   // the network is back
        Assert.True(await r.Until(() => r.Svc.State == LinkState.On, TimeSpan.FromSeconds(60)), "the app did not connect by itself after the network came back:\n" + r.Journal());
        Assert.Equal(r.SA.Id, r.Svc.Current!.Id);
        // «connected» is set inside the connect, the wait ends right after it: the poll above can land between the two (the gate of 1.0.7 failed on that)
        Assert.True(await r.Until(() => !r.Sup.WaitingForNetwork && r.Journal().Contains("сеть вернулась"), TimeSpan.FromSeconds(5)), "the app still waits for the network after it connected:\n" + r.Journal()); lock (r.Waiting) Assert.Equal(new[] { true, false }, r.Waiting);
        Assert.Contains("сеть вернулась", r.Journal());
    }

    /// A click while the app waits cancels the wait (the window shows it as a connect in progress): nothing connects later behind the person's back.
    [RealCoreFact]
    public async Task Cancelling_the_wait_means_no_connect_when_the_network_returns()
    {
        await using var r = Rig.Make();
        r.NetUp = false; r.A.Kill(); r.B.Kill();
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
            await Assert.ThrowsAnyAsync<Exception>(() => r.Sup.ConnectAsync(r.SA, TunnelMode.Proxy, manual: true, ct: cts.Token));
        Assert.True(r.Sup.WaitingForNetwork);
        await r.Sup.DisconnectAsync();
        Assert.False(r.Sup.WaitingForNetwork); Assert.False(r.Sup.Desired);
        r.A.Start(); r.B.Start(); r.NetUp = true;
        await Task.Delay(5000);
        Assert.Equal(LinkState.Off, r.Svc.State);
    }

    /// The network is gone under a RUNNING tunnel: the silent line is not «dead», the app must not walk through every other server (each fails the same way, the cycle ends with «все серверы уже проверены» and the wish
    /// to be connected is dropped). Control: the same silence WITH network leaves the line (AutoSwitchOffTests).
    [RealCoreFact]
    public async Task A_line_silent_because_the_network_is_gone_is_not_replaced()
    {
        await using var r = Rig.Make();
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60))) await r.Sup.ConnectAsync(r.SA, TunnelMode.Proxy, manual: false, ct: cts.Token);
        Assert.Equal(LinkState.On, r.Svc.State);
        r.NetUp = false; r.A.Kill();   // the network goes away under the running tunnel
        await Task.Delay(TimeSpan.FromSeconds(35));   // the fresh-line rule (5 s) and the settled dead-link rule (15 s) both fall inside this
        lock (r.Switched) Assert.True(r.Switched.Count == 0, "the app replaced the line although only the network was gone: " + string.Join("; ", r.Switched) + "\n" + r.Journal());
        Assert.True(r.Sup.Desired, "the wish to be connected was dropped while the network was gone");
        Assert.Contains("[network]", r.Journal());
    }

    /// The owner's evening (2026-12-25, 22:57): the link of the cable dropped three times in a minute under a running session. The server was blamed («не отвечает», «снова отвечает») and the service got a report about it, though the cards of the PC said
    /// at once that there is no network. Now the network is named, once each way, the server is neither blamed nor paused nor left, and the same session goes on. The cards' answer is given by the test, the silence and the return are real.
    [RealCoreFact]
    public async Task A_network_lost_under_a_running_session_is_named_and_the_server_is_not_blamed()
    {
        await using var r = Rig.Make(); r.Sup.NetworkGone = () => !r.NetUp; var told = new List<(bool, bool)>(); int silent = 0; r.Sup.NetworkLostChanged += (lost, works) => { lock (told) told.Add((lost, works)); }; r.Sup.SilenceChanged += s => { if (s is not null) Interlocked.Increment(ref silent); };
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60))) await r.Sup.ConnectAsync(r.SA, TunnelMode.Proxy, manual: true, ct: cts.Token);
        int states = 0; var seen = new List<string>(); r.Svc.StateChanged += s => { Interlocked.Increment(ref states); lock (seen) seen.Add(s.ToString()); };
        r.NetUp = false; r.A.Kill(); Assert.True(await r.Until(() => r.Sup.NoNetwork, TimeSpan.FromSeconds(40)), "the lost network was not named:\n" + r.Journal());
        await Task.Delay(TimeSpan.FromSeconds(25)); Assert.Equal(0, silent); Assert.Null(r.Sup.Silence); lock (r.Switched) Assert.Empty(r.Switched);
        r.A.Start(); r.NetUp = true; Assert.True(await r.Until(() => !r.Sup.NoNetwork, TimeSpan.FromSeconds(60)), "the network is back and nobody noticed:\n" + r.Journal());
        lock (told) Assert.Equal(new[] { (true, false), (false, true) }, told); Assert.False(r.Svc.ServerDialsPaused); lock (seen) Assert.True(silent == 0 && states == 0, $"silences {silent}, states {string.Join(", ", seen)}\n" + r.Journal()); Assert.Equal(LinkState.On, r.Svc.State);
    }

    /// The network is there and every server is gone for a while: until 1.0.39 the cycle ended with «все серверы уже проверены» and the VPN stayed off. The program goes on trying and connects by itself; the person's word ends it.
    [RealCoreFact]
    public async Task A_connection_that_worked_is_brought_back_after_all_servers_were_gone()
    {
        await using var r = Rig.Make(); r.Sup.ServerFirstPause = TimeSpan.FromSeconds(2); var gaveUp = new List<string>(); r.Sup.GaveUp += why => { lock (gaveUp) gaveUp.Add(why); };
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60))) await r.Sup.ConnectAsync(r.SA, TunnelMode.Proxy, manual: false, ct: cts.Token);
        r.A.Kill(); r.B.Kill();
        Assert.True(await r.Until(() => r.Sup.WaitingForServer, TimeSpan.FromSeconds(150)), "the program does not wait for the servers:\n" + r.Journal());
        Assert.True(r.Sup.Desired); lock (gaveUp) Assert.Empty(gaveUp);
        r.A.Start(); r.B.Start();
        Assert.True(await r.Until(() => r.Svc.State == LinkState.On && !r.Sup.WaitingForServer, TimeSpan.FromSeconds(120)), "the program did not come back by itself:\n" + r.Journal());
        r.A.Kill(); r.B.Kill(); Assert.True(await r.Until(() => r.Sup.WaitingForServer, TimeSpan.FromSeconds(150)), "the second loss:\n" + r.Journal());
        await r.Sup.DisconnectAsync(); r.A.Start(); r.B.Start(); await Task.Delay(8000); Assert.False(r.Sup.Desired); Assert.Equal(LinkState.Off, r.Svc.State);
    }

    /// Windows' own verdict is really read on this machine (win10 has the internet): the call works and says so.
    [RealCoreFact]
    public void Windows_answers_whether_the_internet_is_there()
    {
        Assert.True(NetworkConnectivity.InternetUp(), "NCSI of win10 must see the internet");
        Assert.False(NetworkConnectivity.Down());
    }
}
