using System.Diagnostics;
using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// «Менять мёртвый сервер»: with the switch OFF the app never changes the server by itself, with it ON a silent line is left. Proven with REAL cores and REAL official Hysteria servers started locally: the active server is killed while connected and the supervisor is watched.
[Collection("RealCores")]
public class AutoSwitchOffTests
{
    sealed class LocalHysteria : IDisposable
    {
        readonly Process _p; readonly string _work; public string Link { get; }
        public LocalHysteria(CoreBundle bundle, string label)
        {
            _work = Path.Combine(Path.GetTempPath(), "kvn-asw-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(_work);
            const string name = "asw.kvn.test"; var password = Guid.NewGuid().ToString("N");
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, System.Security.Cryptography.HashAlgorithmName.SHA256);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
            File.WriteAllText(Path.Combine(_work, "cert.pem"), cert.ExportCertificatePem()); File.WriteAllText(Path.Combine(_work, "key.pem"), key.ExportPkcs8PrivateKeyPem());
            int port; using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0))) port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
            File.WriteAllText(Path.Combine(_work, "server.yaml"), $"listen: 127.0.0.1:{port}\ntls:\n  cert: '{Path.Combine(_work, "cert.pem")}'\n  key: '{Path.Combine(_work, "key.pem")}'\nauth:\n  type: password\n  password: {password}\n");
            _p = Process.Start(new ProcessStartInfo(bundle.Hysteria, $"server -c \"{Path.Combine(_work, "server.yaml")}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
            Thread.Sleep(1500); Assert.False(_p.HasExited, "the real Hysteria server did not start");
            Link = $"hysteria2://{password}@127.0.0.1:{port}/?insecure=1&pinSHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData))}&sni={name}#{label}";
        }
        /// A freshly written program can be held for a moment by the antivirus of win10 («Access to the path 'xray.exe' is denied», 0.9.46 gate 2026-12-18): the copy is retried, the test itself is unchanged.
        static void CopyWithRetry(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { File.Copy(from, to, overwrite: true); return; }
                catch (Exception e) when ((e is UnauthorizedAccessException or IOException) && i < 9) { Thread.Sleep(500); }
            }
        }
        public void Kill() { try { if (!_p.HasExited) _p.Kill(true); } catch (InvalidOperationException) { } }
        public void Dispose() { Kill(); try { Directory.Delete(_work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// Returns what the supervisor did after the active line died: the switches it announced, whether the selected server changed, and the link state at the end.
    static async Task<(List<string> Switched, bool SelectionKept, LinkState State, bool BackupExists)> RunAsync(SupervisorSettings settings, TimeSpan watch)
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var d = Path.Combine(Path.GetTempPath(), "kvn-aswp-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        using var a = new LocalHysteria(bundle, "line-A"); using var b = new LocalHysteria(bundle, "line-B");
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var sa = lib.AddLink(a.Link); var sb = lib.AddLink(b.Link); Assert.NotEqual(sa.Id, sb.Id);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; bool autoSwitch = settings.AutoSwitch;
        using var sup = new ConnectionSupervisor(svc, lib, () => settings) { NetworkPoll = TimeSpan.FromMinutes(5) };
        var switched = new List<string>(); sup.Switched += (s, why) => { lock (switched) switched.Add(s.Name + " | " + why); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await sup.ConnectAsync(sa, TunnelMode.Proxy, manual: true, ct: cts.Token);
        Assert.Equal(LinkState.On, svc.State); lib.Select(sa.Id);
        a.Kill();   // the active line goes silent while the person has it selected
        var clock = Stopwatch.StartNew(); while (clock.Elapsed < watch) { await Task.Delay(500); lock (switched) if (autoSwitch && switched.Count > 0) break; }
        bool kept; lock (switched) kept = lib.Selected?.Id == sa.Id; var state = svc.State; List<string> log; lock (switched) log = switched.ToList();
        await sup.DisconnectAsync(); return (log, kept, state, sb.Id.Length > 0);
    }

    /// The owner's journal of 2026-12-01: a subscription refresh moved the selection to a dead Hysteria2 line, the app restarted onto it with the FULL start wait (12 s) and no other line was tried. Moved the way a click is, the dead line is left for the next one.
    [RealCoreFact]
    public async Task A_restart_onto_another_dead_line_goes_on_with_a_live_one_like_a_click_does()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var d = Path.Combine(Path.GetTempPath(), "kvn-aswr-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        using var live = new LocalHysteria(bundle, "live"); using var dead = new LocalHysteria(bundle, "dead"); using var spare = new LocalHysteria(bundle, "spare");
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var sLive = lib.AddLink(live.Link); var sDead = lib.AddLink(dead.Link); var sSpare = lib.AddLink(spare.Link);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings(AutoSwitch: true)) { NetworkPoll = TimeSpan.FromMinutes(5) };
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(l); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await sup.ConnectAsync(sLive, TunnelMode.Proxy, manual: true, ct: cts.Token); Assert.Equal(LinkState.On, svc.State);
        dead.Kill();   // the line the refresh selects does not answer
        await sup.SwitchAsync(sDead, TunnelMode.Proxy, manual: false, ct: cts.Token);   // what `ReconnectToSelected` now does when the selected server is another one
        string[] lines; lock (log) lines = log.ToArray();
        Assert.Equal(LinkState.On, svc.State); Assert.NotEqual(sDead.Id, svc.Current!.Id); Assert.Contains(lines, l => l.Contains("[start-fallback]")); Assert.True(sup.Book.InBackoff(sDead.Id, DateTime.UtcNow));
        await sup.DisconnectAsync();
    }

    [RealCoreFact]
    public async Task With_the_switch_off_a_dead_active_server_is_never_replaced_by_the_app()
    {
        var r = await RunAsync(new SupervisorSettings(AutoSwitch: false), TimeSpan.FromSeconds(30));   // the fresh-line failover (5 s) and the settled dead-link rule (15 s) both fall inside this
        Assert.True(r.Switched.Count == 0, "the app changed the server although automatic switching is off: " + string.Join("; ", r.Switched));
        Assert.True(r.SelectionKept, "the selected server was changed by the app"); Assert.Equal(LinkState.On, r.State);   // nothing was torn down either: the person decides
    }

    [RealCoreFact]
    public async Task With_the_switch_on_the_same_dead_server_is_left_for_the_other_line()
    {
        var r = await RunAsync(new SupervisorSettings(AutoSwitch: true), TimeSpan.FromSeconds(45));
        Assert.True(r.Switched.Count >= 1, "the control: with switching on, a silent line must be left for the other one"); Assert.Contains("line-B", r.Switched[0]);
    }

    /// «Уходить с молчащей линии сразу» is its own switch: with it OFF a line that went silent a moment after the connect is NOT left within the fresh window, although the main switch is on (the settled-line rule needs its own longer silence).
    [RealCoreFact]
    public async Task With_the_fast_leave_off_a_line_that_goes_silent_right_after_the_connect_is_kept_for_the_whole_window()
    {
        var r = await RunAsync(new SupervisorSettings(AutoSwitch: true, FastLeave: false), TimeSpan.FromSeconds(30));
        Assert.True(r.Switched.Count == 0, "the app left the line although «Уходить с молчащей линии сразу» is off: " + string.Join("; ", r.Switched)); Assert.True(r.SelectionKept); Assert.Equal(LinkState.On, r.State);
    }

    /// A changed number is accepted end to end (a 2 s wait): the silent line is still left for the other one. (The test does not time the difference from the default 5 s.)
    [RealCoreFact]
    public async Task A_changed_wait_for_an_answer_still_leaves_the_silent_line()
    {
        var r = await RunAsync(new SupervisorSettings(AutoSwitch: true, FreshAnswerSeconds: 2), TimeSpan.FromSeconds(45));
        Assert.True(r.Switched.Count >= 1, "with a 2 s wait the silent line must still be left for the other one"); Assert.Contains("line-B", r.Switched[0]);
    }

    // ---- the settled-line rule on a TCP line: a real local Xray (VLESS over TCP) is the active line, it runs long enough to count as settled, then it is killed ----
    internal sealed class LocalXray : IDisposable
    {
        readonly Process _p; readonly string _work; public string Link { get; }
        public LocalXray(CoreBundle bundle, string label)
        {
            _work = Path.Combine(Path.GetTempPath(), "kvn-asx-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(Path.Combine(_work, "srv"));
            int port; { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); } var id = Guid.NewGuid().ToString();
            var cfg = new System.Text.Json.Nodes.JsonObject { ["log"] = new System.Text.Json.Nodes.JsonObject { ["loglevel"] = "warning" }, ["inbounds"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "vless", ["settings"] = new System.Text.Json.Nodes.JsonObject { ["decryption"] = "none", ["clients"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["id"] = id }) }, ["streamSettings"] = new System.Text.Json.Nodes.JsonObject { ["network"] = "tcp", ["security"] = "none" } }), ["outbounds"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["protocol"] = "freedom" }) };
            File.WriteAllText(Path.Combine(_work, "server.json"), cfg.ToJsonString()); var exe = Path.Combine(_work, "srv", "xray.exe"); CopyWithRetry(bundle.Xray, exe);
            _p = Process.Start(new ProcessStartInfo(exe, $"run -c \"{Path.Combine(_work, "server.json")}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
            for (int i = 0; i < 50; i++) { try { using var t = new System.Net.Sockets.TcpClient(); t.Connect(System.Net.IPAddress.Loopback, port); break; } catch (System.Net.Sockets.SocketException) { Thread.Sleep(100); } }
            Assert.False(_p.HasExited, "the real Xray server did not start"); Link = $"vless://{id}@127.0.0.1:{port}?type=tcp&security=none&encryption=none#{label}";
        }
        /// A freshly written program can be held for a moment by the antivirus of win10 («Access to the path 'xray.exe' is denied», 0.9.46 gate 2026-12-18): the copy is retried, the test itself is unchanged.
        static void CopyWithRetry(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { File.Copy(from, to, overwrite: true); return; }
                catch (Exception e) when ((e is UnauthorizedAccessException or IOException) && i < 9) { Thread.Sleep(500); }
            }
        }
        public void Kill() { try { if (!_p.HasExited) _p.Kill(true); } catch (InvalidOperationException) { } }
        public void Dispose() { Kill(); try { Directory.Delete(_work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static async Task<List<string>> SettledAsync(SupervisorSettings settings, TimeSpan watch, bool udp = false, bool manual = false)
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var d = Path.Combine(Path.GetTempPath(), "kvn-asxp-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        using IDisposable a = udp ? new LocalHysteria(bundle, "line-A") : new LocalXray(bundle, "line-A"); using var b = new LocalXray(bundle, "line-B");
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var sa = lib.AddLink(a is LocalHysteria h ? h.Link : ((LocalXray)a).Link); lib.AddLink(b.Link);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var sup = new ConnectionSupervisor(svc, lib, () => settings) { NetworkPoll = TimeSpan.FromMinutes(5) };
        var switched = new List<string>(); sup.Switched += (s, why) => { lock (switched) switched.Add(s.Name + " | " + why); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await sup.ConnectAsync(sa, TunnelMode.Proxy, manual: manual, ct: cts.Token);   // without a manual hold: the settled rule may replace it
        await Task.Delay(TimeSpan.FromSeconds(settings.FreshWindowSeconds + 8));   // past the fresh window and the TCP warm-up: the line is settled
        if (a is LocalHysteria server) server.Kill(); else ((LocalXray)a).Kill(); var clock = Stopwatch.StartNew(); while (clock.Elapsed < watch) { await Task.Delay(500); lock (switched) if (settings.AutoSwitch && switched.Count > 0) break; }
        await sup.DisconnectAsync(); lock (switched) return switched.ToList();
    }

    [RealCoreFact]
    public async Task A_settled_line_that_goes_silent_is_replaced_after_the_dead_link_time_with_the_switch_on()
    {
        var s = await SettledAsync(new SupervisorSettings(AutoSwitch: true, FastLeave: false, FreshWindowSeconds: 15, DeadLinkSeconds: 8), TimeSpan.FromSeconds(60));
        Assert.True(s.Count >= 1, "a settled TCP line that went silent was not replaced"); Assert.Contains("line-B", s[0]); Assert.Contains("недоступен", s[0]);   // the reason is the settled rule's («активный сервер недоступен N с»), not the fast leave
    }

    /// Issue 16 (2026-12-17): a UDP line that had worked for more than a minute was never left, whatever the switches said.
    [RealCoreFact]
    public async Task A_settled_UDP_line_that_goes_silent_is_replaced_like_a_TCP_line()
    {
        var s = await SettledAsync(new SupervisorSettings(AutoSwitch: true, FastLeave: false, FreshWindowSeconds: 15, DeadLinkSeconds: 8), TimeSpan.FromSeconds(60), udp: true);
        Assert.True(s.Count >= 1, "a settled UDP line that went silent was not replaced"); Assert.Contains("line-B", s[0]); Assert.Contains("недоступен", s[0]);
    }

    /// The other half of the rule stays: a settled server the person chose is not replaced behind their back.
    [RealCoreFact]
    public async Task A_settled_UDP_line_chosen_by_hand_is_kept()
    {
        var s = await SettledAsync(new SupervisorSettings(AutoSwitch: true, FastLeave: false, FreshWindowSeconds: 15, DeadLinkSeconds: 8), TimeSpan.FromSeconds(40), udp: true, manual: true);
        Assert.True(s.Count == 0, "the app replaced a server chosen by hand: " + string.Join("; ", s));
    }

    /// Issue 16, the setting the person asked for («Менять и выбранный вручную», off by default): the same silent server chosen by hand is left, whatever its protocol.
    [RealCoreFact] public Task A_settled_UDP_line_chosen_by_hand_is_replaced_when_the_person_allowed_it() => HandPickedIsReplacedAsync(udp: true);
    [RealCoreFact] public Task A_settled_TCP_line_chosen_by_hand_is_replaced_when_the_person_allowed_it() => HandPickedIsReplacedAsync(udp: false);
    static async Task HandPickedIsReplacedAsync(bool udp)
    {
        var s = await SettledAsync(new SupervisorSettings(AutoSwitch: true, FastLeave: false, FreshWindowSeconds: 15, DeadLinkSeconds: 8, ReplaceHandPicked: true), TimeSpan.FromSeconds(60), udp: udp, manual: true);
        Assert.True(s.Count >= 1, "the app kept a silent server chosen by hand although replacing it is allowed"); Assert.Contains("line-B", s[0]); Assert.Contains("недоступен", s[0]);
    }

    /// The way back to an own AmneziaWG server asks it for real: the real server answers, the same key at a port where nothing listens does not. Until 1.0.30 this check refused every such server, so the app never returned to one.
    [RealCoreFact]
    public async Task The_check_for_the_way_back_tells_a_living_AmneziaWG_server_from_a_silent_one()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-awgback-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var probe = new LatencyProbe(bundle, d, new BootstrapDns());
        var node = Kvn.Runtime.PlanNode.From(Kvn.Import.LinkParser.ParseSingle(RealData.Text("awg.conf")), "awg-back"); var ok = await probe.AnswersAsync(node, false, null, CancellationToken.None); Assert.True(ok.State == ProbeResult.Ok, ok.Reason);
        var silent = node with { Outbound = (System.Text.Json.Nodes.JsonObject)node.Outbound.DeepClone() }; foreach (var peer in silent.Outbound["peers"]!.AsArray()) { peer!["address"] = "127.0.0.1"; peer["port"] = 9; }
        var no = await probe.AnswersAsync(silent, false, null, CancellationToken.None); Assert.Equal(ProbeResult.NoAnswer, no.State); Assert.False(Directory.Exists(Path.Combine(d, "awg-check")), "the folder of the check stays behind");
        Assert.Empty(System.Diagnostics.Process.GetProcessesByName("zapret-amnezia"));
    }

    /// The new switch lets nothing happen by itself: with «Менять мёртвый сервер» off the server stays.
    [RealCoreFact]
    public async Task Allowing_a_hand_picked_server_to_be_replaced_does_nothing_while_the_main_switch_is_off()
    {
        var s = await SettledAsync(new SupervisorSettings(AutoSwitch: false, FastLeave: false, FreshWindowSeconds: 15, DeadLinkSeconds: 8, ReplaceHandPicked: true), TimeSpan.FromSeconds(40), udp: true, manual: true);
        Assert.True(s.Count == 0, "the app replaced a server although «Менять мёртвый сервер» is off: " + string.Join("; ", s));
    }

    [RealCoreFact]
    public async Task A_settled_line_that_goes_silent_is_kept_with_the_switch_off()
    {
        var s = await SettledAsync(new SupervisorSettings(AutoSwitch: false, FastLeave: false, FreshWindowSeconds: 15, DeadLinkSeconds: 8), TimeSpan.FromSeconds(40));
        Assert.True(s.Count == 0, "the app replaced a settled line although the switch is off: " + string.Join("; ", s));
    }
}
