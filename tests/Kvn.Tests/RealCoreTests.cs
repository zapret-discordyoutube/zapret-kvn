using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Net;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Masking;
using Kvn.Services;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// Real cores, real server: needs the native core bundle (KVN_CORE_DIR, default C:\Users\privacy\kvn-next-core) and the real test subscription.
public sealed class RealCoreFactAttribute : FactAttribute
{
    public static string CoreDir => Environment.GetEnvironmentVariable("KVN_CORE_DIR") is { Length: > 0 } d ? d : @"C:\Users\privacy\kvn-next-core";
    public RealCoreFactAttribute() { if (!RealData.Available || !File.Exists(Path.Combine(CoreDir, "sing-box.exe"))) Skip = "no real core bundle or real test data here"; }
}

/// Needs the real core bundle and a real NaiveProxy key; without a key the test is skipped, which is an honest "unproven".
public sealed class RealNaiveFactAttribute : FactAttribute
{
    public RealNaiveFactAttribute()
    {
        if (!RealData.Available || !File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "naive.exe"))) Skip = "no real core bundle or real test data here";
        else if (RealCoreTests.NaiveKeyFile is null) Skip = "UNPROVEN: no real NaiveProxy test key here (KVN_TEST_NAIVE_KEY or ~/.config/kvn-test-naive-key-win)";
    }
}

/// TUN tests change the routes of the machine: they run only on request (KVN_E2E_TUN=1), elevated, and only when the harness has started a watchdog
/// (KVN_TUN_WATCHDOG = the file that tells the watchdog the test finished) that kills the cores if the test hangs.
public sealed class RealTunFactAttribute : FactAttribute
{
    static bool Admin => new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    public RealTunFactAttribute()
    {
        if (!RealData.Available || !File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"))) Skip = "no real core bundle or real test data here";
        else if (Environment.GetEnvironmentVariable("KVN_E2E_TUN") != "1") Skip = "TUN test changes machine routes: set KVN_E2E_TUN=1";
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KVN_TUN_WATCHDOG"))) Skip = "TUN test needs the watchdog harness (KVN_TUN_WATCHDOG)";
        else if (!Admin) Skip = "TUN needs an elevated process";
    }
}

/// All tests that start real cores share ports (1390/1391, 11808...) and the machine's network: they must never run in parallel.
[Collection("RealCores")]
public class RealCoreTests
{
    internal static int CoreProcessesRunning(string dir) => new[] { "xray", "sing-box", "hysteria", "zapret-amnezia", "naive" }.SelectMany(Process.GetProcessesByName).Count(p => { try { return p.MainModule?.FileName?.StartsWith(dir, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } });

    static async Task PageThroughTunnel(string source, bool expectXray)
    {
        var imported = RealData.ImportAll(); int index = imported.FindIndex(x => x.source == source); Assert.True(index >= 0);
        await PageThroughTunnel(source, PlanNode.From(imported[index].node, $"real-{index}"));
    }

    internal static async Task PageThroughTunnel(string source, PlanNode node)
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-m3-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var plan = RuntimePlanner.PlanProxy(doc, node, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); var clock = Stopwatch.StartNew(); long connectedMs = 0, pageMs = 0, probeMs = 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await session.StartAsync(plan, cts.Token); connectedMs = clock.ElapsedMilliseconds;
            Assert.Equal(SessionState.Connected, session.State);
            if (source == "hysteria2") Assert.Contains("\"maxIdleTimeout\": \"120s\"", File.ReadAllText(Path.Combine(work, "runtime", "hysteria.json")));   // a gap of 40 s of the network must not end the connections
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            var page = Stopwatch.StartNew(); var body = await http.GetStringAsync("http://example.com/", cts.Token); pageMs = page.ElapsedMilliseconds;
            Assert.Contains("Example Domain", body);
            probeMs = (long)(await session.ProbeAsync(ct: cts.Token)).TotalMilliseconds;
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        finally { await session.StopAsync(); }
        await Task.Delay(500);
        Assert.Equal(0, CoreProcessesRunning(bundle.Directory));   // no core outlives the session
        Assert.False(Directory.Exists(Path.Combine(work, "runtime")), "configs with secrets must be deleted");
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"{source}: connected in {connectedMs} ms, first page {pageMs} ms, probe {probeMs} ms{Environment.NewLine}");
    }

    [RealCoreFact] public Task Real_VLESS_server_brings_a_real_page_through_Xray_and_sing_box_in_proxy_mode() => PageThroughTunnel("vless", true);
    [RealCoreFact] public Task Real_Hysteria2_server_brings_a_real_page_through_Hysteria_and_sing_box_in_proxy_mode() => PageThroughTunnel("hysteria2", false);
    [RealCoreFact] public Task Real_AmneziaWG_server_brings_a_real_page_through_Amnezia_and_sing_box_in_proxy_mode() => PageThroughTunnel("awg", false);
    /// A config whose AllowedIPs is a list of networks: the page is outside the list and still comes, the routes decide what goes into the VPN.
    [RealCoreFact] public Task Real_AmneziaWG_server_with_a_list_of_networks_still_brings_a_page() => PageThroughTunnel("awg", PlanNode.From(Kvn.Import.LinkParser.ParseSingle(WireGuardAllowedIpsTests.WithList()), "real-awg-list"));

    /// Addresses without masks, as many generated configs have them: the helper used to refuse the server («invalid tunnel address»).
    [RealCoreFact] public Task Real_AmneziaWG_server_whose_addresses_have_no_masks_brings_a_page() => PageThroughTunnel("awg", PlanNode.From(Kvn.Import.LinkParser.ParseSingle(WireGuardAllowedIpsTests.WithoutMasks()), "real-awg-bare"));

    /// The same REAL Hysteria2 key with ONE value changed (the password): the client's listener opens at once and the server is only asked on the first request, so only the functional readiness probe can tell. The connect must fail with the probe's own message instead of reporting «connected».
    [RealCoreFact]
    public async Task A_real_Hysteria2_key_with_a_wrong_password_fails_the_connect_instead_of_reporting_connected()
    {
        var imported = RealData.ImportAll(); var real = imported.First(x => x.source == "hysteria2").node;
        var link = (real.Link ?? "").Trim(); int at = link.IndexOf("://", StringComparison.Ordinal) + 3, end = link.IndexOf('@', at); Assert.True(end > at, "the real link carries the password before the @");
        var node = PlanNode.From(LinkParser.ParseSingle(link[..at] + "wrong-" + Guid.NewGuid().ToString("N")[..8] + link[end..]), "real-wrong-password");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-m3-" + Guid.NewGuid().ToString("N")[..8]);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")) { HysteriaReadyWait = TimeSpan.FromSeconds(6) }; var clock = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var e = await Assert.ThrowsAsync<SessionException>(() => session.StartAsync(plan, cts.Token));
            Assert.Equal("TunnelNotReady", e.Kind); Assert.Contains("Hysteria", e.Message); Assert.True(clock.Elapsed < TimeSpan.FromSeconds(25), $"failed after {clock.Elapsed.TotalSeconds:0.0} s");
        }
        finally { await session.StopAsync(); }
        await Task.Delay(500); Assert.Equal(0, CoreProcessesRunning(bundle.Directory));
    }

    /// A REAL Hysteria2 server (the official `hysteria server`, started here) that answers over IPv4 only, behind a name whose trusted answer lists an IPv6 address first: the client must pin IPv6, hear nothing for the 4 s window and restart on IPv4, ending connected with
    /// a real page. This is the IPv4 restart that win10 could not show before (it has no IPv6 network): the IPv6 address here is the machine's own `::1`, where nothing listens, which for UDP is exactly a silent IPv6. Only the NAME lookup is local; both cores are the real ones.
    static async Task<(List<string> Log, int? Family, double Seconds, string Page)> HysteriaBehindName(string listen, bool ipv6First)
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-hy6-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        const string name = "hy-local.kvn.test"; var password = Guid.NewGuid().ToString("N");
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=" + name, key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllText(Path.Combine(work, "cert.pem"), cert.ExportCertificatePem()); File.WriteAllText(Path.Combine(work, "key.pem"), key.ExportPkcs8PrivateKeyPem());
        int port; using (var probe = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        File.WriteAllText(Path.Combine(work, "server.yaml"), $"listen: {listen.Replace("{port}", port.ToString())}\ntls:\n  cert: '{Path.Combine(work, "cert.pem")}'\n  key: '{Path.Combine(work, "key.pem")}'\nauth:\n  type: password\n  password: {password}\n");
        using var server = Process.Start(new ProcessStartInfo(bundle.Hysteria, $"server -c \"{Path.Combine(work, "server.yaml")}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
        try
        {
            await Task.Delay(1500); Assert.False(server.HasExited, "the real Hysteria server did not start");
            var node = PlanNode.From(LinkParser.ParseSingle($"hysteria2://{password}@{name}:{port}/?insecure=1&pinSHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData))}&sni={name}#local"), "local-hy");
            var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work), "default.json");
            var dns = new BootstrapDns(null, (_, _, _, _) => Task.FromResult(new HashSet<string> { "::1", "127.0.0.1" }));
            ServerFamily.Memory.Reset();
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), dns) { Ipv6First = ipv6First }; var log = new List<string>(); session.Event += e => { lock (log) log.Add(e.Text); };
            var clock = Stopwatch.StartNew(); string page = ""; double seconds; int? family;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await session.StartAsync(plan, cts.Token);
                using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) }; page = await http.GetStringAsync("http://example.com/", cts.Token);
            }
            finally { seconds = clock.Elapsed.TotalSeconds; family = session.PinnedFamily; await session.StopAsync(); }
            lock (log) return (log.ToList(), family, seconds, page);
        }
        // the program file can be deleted only after the process has really ended: on a loaded computer the delete came first and «xray.exe is denied» failed a test whose page had come back (2026-12-28)
        finally { try { if (!server.HasExited) server.Kill(true); server.WaitForExit(10000); } catch (InvalidOperationException) { } try { Directory.Delete(work, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    [RealCoreFact]
    public async Task A_real_Hysteria_server_silent_over_IPv6_is_reached_over_IPv4_after_the_four_second_window()
    {
        var (log, family, seconds, page) = await HysteriaBehindName("127.0.0.1:{port}", ipv6First: true);
        Assert.Contains("Example Domain", page);
        Assert.Contains(log, l => l.Contains("[hysteria][stage=resolve]") && l.Contains("IPv6")); Assert.Contains(log, l => l.Contains("[hysteria][stage=address_family]") && l.Contains("повторяю по IPv4")); Assert.Contains(log, l => l.Contains("[hysteria][stage=resolve]") && l.Contains("IPv4"));
        Assert.Equal(4, family); Assert.InRange(seconds, 3.5, 20);   // the window, then the restart: never the full 15 s of a silent server
    }

    /// SOCKS inside TLS has no sing-box shape (its socks outbound has no `tls`), so the planner hands such a node to Xray. Proven end to end with the real thing on both ends: the real `xray` as a SOCKS-over-TLS SERVER (its own inbound, a pinned
    /// self-signed certificate), and the app's real chain to it (sing-box listener -> Xray sidecar `socks` outbound with TLS -> that server -> the internet): a real page comes back.
    [RealCoreFact]
    public async Task A_real_Xray_SOCKS_over_TLS_server_is_reached_through_the_Xray_core_and_brings_a_real_page()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-socks-tls-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=socks-tls.kvn.test", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(false, false, 0, false));
        var sans = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder(); sans.AddDnsName("socks-tls.kvn.test"); req.CertificateExtensions.Add(sans.Build());
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllText(Path.Combine(work, "cert.pem"), cert.ExportCertificatePem()); File.WriteAllText(Path.Combine(work, "key.pem"), key.ExportPkcs8PrivateKeyPem());
        int port; { var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        string user = "u" + Guid.NewGuid().ToString("N")[..6], pass = Guid.NewGuid().ToString("N");
        var serverConfig = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "socks",
                ["settings"] = new JsonObject { ["auth"] = "password", ["udp"] = false, ["accounts"] = new JsonArray(new JsonObject { ["user"] = user, ["pass"] = pass }) },
                ["streamSettings"] = new JsonObject { ["network"] = "tcp", ["security"] = "tls", ["tlsSettings"] = new JsonObject { ["certificates"] = new JsonArray(new JsonObject { ["certificateFile"] = Path.Combine(work, "cert.pem"), ["keyFile"] = Path.Combine(work, "key.pem") }) } },
            }),
            ["outbounds"] = new JsonArray(new JsonObject { ["protocol"] = "freedom" }),
        };
        File.WriteAllText(Path.Combine(work, "server.json"), serverConfig.ToJsonString());
        Directory.CreateDirectory(Path.Combine(work, "srv")); var serverExe = Path.Combine(work, "srv", "xray.exe"); File.Copy(bundle.Xray, serverExe);   // a copy, so the check «no core of the bundle outlives the session» does not count the test's own server
        using var server = Process.Start(new ProcessStartInfo(serverExe, $"run -c \"{Path.Combine(work, "server.json")}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
        try
        {
            for (int i = 0; i < 50; i++) { try { using var t = new System.Net.Sockets.TcpClient(); await t.ConnectAsync(IPAddress.Loopback, port); break; } catch (System.Net.Sockets.SocketException) { await Task.Delay(100); } }
            Assert.False(server.HasExited, "the real Xray server did not start");
            var pin = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData)).ToLowerInvariant();
            var link = new JsonObject
            {
                ["protocol"] = "socks", ["settings"] = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["address"] = "127.0.0.1", ["port"] = port, ["users"] = new JsonArray(new JsonObject { ["user"] = user, ["pass"] = pass }) }) },
                ["streamSettings"] = new JsonObject { ["network"] = "tcp", ["security"] = "tls", ["tlsSettings"] = new JsonObject { ["serverName"] = "socks-tls.kvn.test", ["pinnedPeerCertSha256"] = pin } },
            }.ToJsonString();
            var node = PlanNode.From(LinkParser.ParseSingle(link), "local-socks-tls"); Assert.Equal(ProtocolCore.Xray, node.Core);
            await PageThroughTunnel("socks-tls (local real Xray server)", node);
        }
        // the program file can be deleted only after the process has really ended: on a loaded computer the delete came first and «xray.exe is denied» failed a test whose page had come back (2026-12-28)
        finally { try { if (!server.HasExited) server.Kill(true); server.WaitForExit(10000); } catch (InvalidOperationException) { } try { Directory.Delete(work, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// A single Hysteria line with no spare to try and nothing listening (the real client against a port where no server runs): the connect gives up with the probe's own message after the full 15 s, never hangs and never reports «connected».
    [RealCoreFact]
    public async Task A_single_Hysteria_line_with_a_dead_server_fails_after_the_full_wait_and_not_before()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-hy-dead-" + Guid.NewGuid().ToString("N")[..8]);
        int port; using (var probe = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        var node = PlanNode.From(LinkParser.ParseSingle($"hysteria2://{Guid.NewGuid():N}@dead-hy.kvn.test:{port}/?insecure=1&pinSHA256={new string('a', 64)}&sni=dead-hy.kvn.test#dead"), "dead-hy");
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work), "default.json");
        var dns = new BootstrapDns(null, (_, _, _, _) => Task.FromResult(new HashSet<string> { "127.0.0.1" }));
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"), dns); var clock = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var e = await Assert.ThrowsAsync<SessionException>(() => session.StartAsync(plan, cts.Token));
            Assert.Equal("TunnelNotReady", e.Kind); Assert.Contains("Hysteria", e.Message); Assert.InRange(clock.Elapsed.TotalSeconds, 14, 25);
        }
        finally { await session.StopAsync(); }
        await Task.Delay(500); Assert.Equal(0, CoreProcessesRunning(bundle.Directory));
    }

    /// With «IPv6 first» OFF the connection goes over IPv4 and says nothing about the family: switching it on a minute later must still try IPv6 first (a note «IPv4 worked» would send it to IPv4 until the memory expires).
    [RealCoreFact]
    public async Task A_connect_with_IPv6_first_off_leaves_no_family_memory_so_switching_it_on_still_tries_IPv6_first()
    {
        var (log, family, _, page) = await HysteriaBehindName("127.0.0.1:{port}", ipv6First: false);
        Assert.Contains("Example Domain", page); Assert.Equal(4, family); Assert.DoesNotContain(log, l => l.Contains("[hysteria][stage=address_family]"));
        Assert.True(ServerFamily.Memory.PreferIpv6("hy-local.kvn.test", true), "the family memory holds an entry written by a connect that was not IPv6-first");
    }

    [RealCoreFact]
    public async Task A_real_dual_stack_Hysteria_server_is_reached_over_IPv6_first_without_any_restart()
    {
        var (log, family, seconds, page) = await HysteriaBehindName("'[::]:{port}'", ipv6First: true);   // answers on ::1 as well as on 127.0.0.1
        Assert.Contains("Example Domain", page); Assert.DoesNotContain(log, l => l.Contains("[hysteria][stage=address_family]")); Assert.Equal(6, family); Assert.True(seconds < 8, $"{seconds:0.0} s");
    }

    /// A tester's PC 2026-12-02: the internal Clash API port could not be bound by sing-box and the app took a healthy server for dead. With the REAL sing-box and a REAL VLESS node of the test person: the Clash API port is held by another listener (exactly what «Only one usage of each
    /// socket address» means), the real core dies at start and the session must say «LocalPort» with that port, not a generic core failure that would shelve the server.
    [RealCoreFact]
    public async Task A_real_core_that_cannot_bind_its_clash_port_fails_as_a_local_port_problem_and_not_as_a_server_problem()
    {
        var imported = RealData.ImportAll(); int index = imported.FindIndex(x => x.source == "vless"); Assert.True(index >= 0); var node = PlanNode.From(imported[index].node, $"real-{index}");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-lp-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, node, new SystemPlanEnvironment(bundle, work), "default.json");
        var holder = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); holder.Start(); int busy = ((System.Net.IPEndPoint)holder.LocalEndpoint).Port;   // another program on the port
        try
        {
            var experimental = (System.Text.Json.Nodes.JsonObject)((System.Text.Json.Nodes.JsonObject)plan["singbox_config"]!)["experimental"]!; ((System.Text.Json.Nodes.JsonObject)experimental["clash_api"]!)["external_controller"] = $"127.0.0.1:{busy}";
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var failure = await Assert.ThrowsAsync<SessionException>(() => session.StartAsync(plan, cts.Token));
            Assert.Equal(LocalPortFailure.Kind, failure.Kind); Assert.Equal(busy, failure.Data["port"]); Assert.Contains(busy.ToString(), failure.Message);
        }
        finally { holder.Stop(); }
        await Task.Delay(500); Assert.Equal(0, CoreProcessesRunning(bundle.Directory));   // nothing is left running
    }

    /// A real NaiveProxy key of the test person (the bot issues it for a day or two): `KVN_TEST_NAIVE_KEY`, else the first that exists of `~/.config/kvn-test-naive-rufristal-key` (a live exit, 2026-12-01), `kvn-test-naive-key-win`, `kvn-test-naive-key` (the last one went dead on 2026-12-01: the stock client fails its TLS too). Never printed.
    public static string? NaiveKeyFile => Environment.GetEnvironmentVariable("KVN_TEST_NAIVE_KEY") is { Length: > 0 } e ? e
        : new[] { "kvn-test-naive-rufristal-key", "kvn-test-naive-key-win", "kvn-test-naive-key" }.Select(n => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", n)).FirstOrDefault(File.Exists);

    [RealNaiveFact]
    public async Task Real_NaiveProxy_key_brings_a_real_page_through_the_stock_naive_client_and_sing_box_in_proxy_mode()
    {
        var node = LinkParser.ParseSingle(File.ReadAllText(NaiveKeyFile!).Trim());
        Assert.Equal("naive", node.Scheme); Assert.Equal(ProtocolCore.Naive, ProtocolOwner.Of(node.Info));
        await PageThroughTunnel("naive", PlanNode.From(node, "real-naive"));
    }


    /// Masking on the REAL node: the masked copy the connect would run, with the notes (a note is the reason a feature was left out for this server's shape).
    static PlanNode MaskedReal(string source, MaskingSettings settings, out List<string> notes)
    {
        var imported = RealData.ImportAll(); int index = imported.FindIndex(x => x.source == source); Assert.True(index >= 0);
        var node = PlanNode.From(imported[index].node, $"real-{index}"); notes = new List<string>(); return MaskingRuntime.Mask(node, settings, notes);
    }
    static MaskingSettings Global(Preset p, params Preset[] more) => new(true, more.Aggregate(p.Masking, (acc, x) => new MaskSet { WireGuard = x.Masking.WireGuard ?? acc.WireGuard, Xray = x.Masking.Xray is { } xs ? new XrayShaping { Mux = xs.Mux ?? acc.Xray?.Mux, Xmux = xs.Xmux ?? acc.Xray?.Xmux, Fragment = xs.Fragment ?? acc.Xray?.Fragment, Desync = xs.Desync ?? acc.Xray?.Desync } : acc.Xray, Singbox = x.Masking.Singbox ?? acc.Singbox }));

    [RealCoreFact]
    public async Task Real_VLESS_server_accepts_Xray_mux_and_TLS_fragment_masking_and_still_brings_a_page()
    {
        var node = MaskedReal("vless", Global(Presets.XrayMux, Presets.XrayFragmentPreset), out var notes);
        var stream = node.Outbound["streamSettings"] as System.Text.Json.Nodes.JsonObject;
        Assert.True(stream?["finalmask"] is not null, "the TLS fragment must be in the Xray config of this real server (notes: " + string.Join(" | ", notes) + ")");
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"masking vless mux+fragment: mux {(node.Outbound["mux"] is not null ? "applied" : "left out")}, notes: {string.Join(" | ", notes)}{Environment.NewLine}");
        await PageThroughTunnel("vless", node);
    }

    [RealCoreFact]
    public async Task Real_AmneziaWG_server_accepts_junk_and_the_DNS_like_I1_packet_and_still_brings_a_page()
    {
        var node = MaskedReal("awg", Global(Presets.WireGuardDns()), out var notes);
        var amnezia = node.Outbound["amnezia"] as System.Text.Json.Nodes.JsonObject; Assert.True(amnezia?["i1"] is not null && amnezia["jc"] is not null, "junk and I1 must be on the endpoint: " + string.Join(" | ", notes));
        await PageThroughTunnel("awg", node);
    }

    /// The packet tricks run in sing-box over the WinDivert driver: elevated process only.
    [RealCoreFact]
    public async Task Real_VLESS_server_works_with_the_fake_packet_trick_and_with_disorder_in_proxy_mode_elevated()
    {
        if (!AdminFactAttribute.Admin) { File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "masking desync: UNPROVEN in this run (not elevated)" + Environment.NewLine); return; }
        foreach (var preset in new[] { Presets.DesyncFake, Presets.DesyncDisorder })
        {
            var node = MaskedReal("vless", Global(preset), out var notes);
            Assert.True(node.Outbound.ContainsKey(Kvn.Runtime.Desync.CarryKey), $"{preset.Id}: the plan must be carried on the masked outbound (notes: {string.Join(" | ", notes)})");
            await PageThroughTunnel("vless", node); await Task.Delay(1500);
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"masking desync {preset.Id}: page loaded through the real server{Environment.NewLine}");
        }
    }

    /// RECORDER, not a check: with KVN_CAPTURE_CLASH=1 it runs a real session, makes real requests through it from two programs (this test host and curl.exe) and saves what the clash API answers every 400 ms
    /// (`kvn-clash-capture.json` in the temp folder) so the per-program traffic code can be proven on real answers, in both implementations. The requests go to neutral hosts only.
    [RealCoreFact]
    public async Task Recorder_of_real_clash_connections_for_the_per_program_traffic_proof()
    {
        if (Environment.GetEnvironmentVariable("KVN_CAPTURE_CLASH") != "1") return;
        var imported = RealData.ImportAll(); int index = imported.FindIndex(x => x.source == "vless"); var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-clash-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, PlanNode.From(imported[index].node, $"real-{index}"), new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await session.StartAsync(plan, cts.Token); int clash = plan["clash_api_port"]!.GetValue<int>(); var snapshots = new List<(double At, string Text)>(); var clock = Stopwatch.StartNew(); using var stop = new CancellationTokenSource();
        var poller = Task.Run(async () => { while (!stop.IsCancellationRequested) { var t = await ClashApi.ConnectionsTextAsync(clash); if (t is not null) lock (snapshots) snapshots.Add((clock.Elapsed.TotalSeconds, t)); try { await Task.Delay(400, stop.Token); } catch (OperationCanceledException) { } } });
        try
        {
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(30) };
            await Task.Delay(800);
            foreach (var url in new[] { "http://example.com/", "https://www.gstatic.com/generate_204", "https://example.com/", "https://yandex.ru/robots.txt" }) { try { await http.GetStringAsync(url); } catch (HttpRequestException) { } await Task.Delay(500); }
            using var curl = Process.Start(new ProcessStartInfo("curl.exe", $"-s -o NUL -x http://127.0.0.1:{session.HttpPort} --max-time 20 https://www.gstatic.com/generate_204 http://example.com/") { UseShellExecute = false, CreateNoWindow = true })!;
            using var held = new System.Net.Sockets.TcpClient(); await held.ConnectAsync("127.0.0.1", session.HttpPort); var stream = held.GetStream(); await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("GET http://example.com/ HTTP/1.1\r\nHost: example.com\r\nConnection: keep-alive\r\n\r\n")); await Task.Delay(2500);
            await curl.WaitForExitAsync(cts.Token); await Task.Delay(1500);
        }
        finally { stop.Cancel(); await poller; await session.StopAsync(); }
        Assert.True(snapshots.Count > 8, $"too few snapshots: {snapshots.Count}");
        var json = new System.Text.Json.Nodes.JsonArray(snapshots.Select(s => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["at"] = s.At, ["payload"] = System.Text.Json.Nodes.JsonNode.Parse(s.Text) }).ToArray());
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "kvn-clash-capture.json"), json.ToJsonString());
        Assert.Contains(snapshots, s => s.Text.Contains("processPath", StringComparison.Ordinal));
    }

    /// The native pool (provider file + selector): two REAL sing-box Shadowsocks servers on loopback (the same real core, started as servers), the client plan with both in the pool, a page through the first, then the first
    /// server is stopped and the second is selected through the Clash API without restarting the front: the page loads again. No real sing-box-owned server exists in the test subscription, so loopback servers are the honest stand-in.
    [RealCoreFact]
    public async Task Real_sing_box_pool_switches_to_another_server_through_the_clash_api_without_restarting_the_front()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-pool-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        int[] ports = { 18381, 18382 }; var servers = new List<Process>(); var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        try
        {
            foreach (var port in ports)
            {
                var cfg = Path.Combine(work, $"server{port}.json");
                File.WriteAllText(cfg, new System.Text.Json.Nodes.JsonObject { ["log"] = new System.Text.Json.Nodes.JsonObject { ["level"] = "error" }, ["inbounds"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["type"] = "shadowsocks", ["listen"] = "127.0.0.1", ["listen_port"] = port, ["method"] = "2022-blake3-aes-128-gcm", ["password"] = key }), ["outbounds"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["type"] = "direct" }) }.ToJsonString());
                var psi = new ProcessStartInfo(bundle.SingBox) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bundle.Directory }; foreach (var a in new[] { "run", "-c", cfg }) psi.ArgumentList.Add(a); servers.Add(Process.Start(psi)!);
            }
            await Task.Delay(1500);
            PlanNode Node(int i) => PlanNode.From(LinkParser.ParseSingle($"ss://{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("2022-blake3-aes-128-gcm:" + key)).TrimEnd('=')}@127.0.0.1:{ports[i]}#pool{i}"), $"pool-{i}");
            var pool = new List<PlanNode> { Node(0), Node(1) }; var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
            var plan = RuntimePlanner.PlanProxy(doc, pool[0], new SystemPlanEnvironment(bundle, work), "default.json", pool);
            Assert.NotNull(plan["provider_payload"]); Assert.Equal(2, plan["selector_tags"]!.AsObject().Count);
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await session.StartAsync(plan, cts.Token); int clash = plan["clash_api_port"]!.GetValue<int>();
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
            using var api = new HttpClient(new HttpClientHandler { UseProxy = false });
            async Task<string> Now() => System.Text.Json.JsonDocument.Parse(await api.GetStringAsync($"http://127.0.0.1:{clash}/proxies/proxy", cts.Token)).RootElement.GetProperty("now").GetString()!;
            Assert.Equal(plan["selected_outbound_tag"]!.ToString().Split('/')[1], (await Now()).Split('/').Last());
            var frontBefore = Process.GetProcessesByName("sing-box").Select(p => p.Id).ToHashSet();
            servers[0].Kill(true); await Task.Delay(500);
            var second = plan["selector_tags"]!["pool-1"]!.ToString(); await ConnectionSession.SelectOutboundAsync(clash, "proxy", second, cts.Token);
            Assert.Equal(second.Split('/').Last(), (await Now()).Split('/').Last());
            Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/?second", cts.Token));
            Assert.Subset(Process.GetProcessesByName("sing-box").Select(p => p.Id).ToHashSet(), frontBefore.Where(id => id != servers[0].Id).ToHashSet());   // the front was not restarted
            await session.StopAsync(); Assert.False(File.Exists(Path.Combine(work, "runtime", "singbox_nodes.json")), "the provider file holds the servers' keys: it must be gone");
        }
        finally { foreach (var s in servers) { try { if (!s.HasExited) s.Kill(true); } catch (InvalidOperationException) { } } try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    /// The public address as the machine sees it, with no proxy setting. (The template blocks api.ipify.org, ifconfig.me and similar on purpose.)
    static async Task<string> PublicAddress()
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(12) };
        var errors = new List<string>();
        foreach (var url in new[] { "https://icanhazip.com", "https://api64.ipify.org", "https://ifconfig.co/ip", "https://ipinfo.io/ip" })
            try { return (await http.GetStringAsync(url)).Trim(); } catch (Exception e) { errors.Add($"{new Uri(url).Host}: {e.GetType().Name} {e.InnerException?.Message ?? e.Message}"); }
        throw new InvalidOperationException("no address echo service answered: " + string.Join(" | ", errors));
    }

    [RealTunFact]
    public async Task Real_VLESS_server_carries_the_whole_machine_through_TUN_and_the_network_is_restored_after()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-tun-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var imported = RealData.ImportAll(); int index = imported.FindIndex(x => x.source == "vless"); Assert.True(index >= 0);
        var before = await PublicAddress();
        var plan = RuntimePlanner.PlanTun(doc, PlanNode.From(imported[index].node, $"real-{index}"), new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); string? tun = null; var clock = Stopwatch.StartNew(); long upMs = 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await session.StartAsync(plan, cts.Token); upMs = clock.ElapsedMilliseconds; tun = session.TunInterface;
            Assert.NotNull(tun);
            using var direct = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(25) };   // NO proxy: only the TUN can carry this
            Assert.Contains("Example Domain", await direct.GetStringAsync("http://example.com/", cts.Token));
            // Programs are told IPv4 only: a public IPv6 address is refused at the first packet. Accepted and broken a moment later (until 1.0.14), a browser showed ERR_CONNECTION_RESET and did not try IPv4. DNS over IPv6 is hijacked, not refused.
            var six = System.Net.IPAddress.Parse("2606:4700:4700::1111"); var refusal = Stopwatch.StartNew();
            using (var v6 = new System.Net.Sockets.TcpClient(System.Net.Sockets.AddressFamily.InterNetworkV6))
            {
                var refused = await Assert.ThrowsAsync<System.Net.Sockets.SocketException>(async () => await v6.ConnectAsync(six, 443, cts.Token)); long refusedMs = refusal.ElapsedMilliseconds;
                Assert.Equal(System.Net.Sockets.SocketError.ConnectionRefused, refused.SocketErrorCode); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"TUN vless: public IPv6 refused in {refusedMs} ms{Environment.NewLine}");
            }
            using (var dns6 = new System.Net.Sockets.UdpClient(System.Net.Sockets.AddressFamily.InterNetworkV6))
            {
                byte[] ask = { 0x4b, 0x56, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 1, 0, 1 };
                await dns6.SendAsync(ask, new System.Net.IPEndPoint(six, 53), cts.Token); using var limit = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); limit.CancelAfter(TimeSpan.FromSeconds(8));
                var got = await dns6.ReceiveAsync(limit.Token); Assert.True(got.Buffer.Length > ask.Length && got.Buffer[0] == ask[0] && got.Buffer[1] == ask[1], "a DNS question to a public IPv6 resolver is answered by the tunnel's DNS");
            }
            // The strongest proof is the core's own account: an HTTP request held open is listed by the clash API with the chain it was routed through.
            // (The public address is only informational: a node's exit can legitimately equal the machine's own address.)
            int clash = plan["clash_api_port"]!.GetValue<int>(); string chain = "";
            using (var held = new System.Net.Sockets.TcpClient())
            {
                await held.ConnectAsync("example.com", 80, cts.Token); var s = held.GetStream(); var req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: example.com\r\nConnection: keep-alive\r\n\r\n"); await s.WriteAsync(req, cts.Token);
                await Task.Delay(800, cts.Token);
                using var api = new HttpClient(new HttpClientHandler { UseProxy = false }); var json = await api.GetStringAsync($"http://127.0.0.1:{clash}/connections", cts.Token);
                foreach (var c in System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("connections").EnumerateArray())
                    if (c.GetProperty("metadata").GetProperty("host").GetString() == "example.com") chain = string.Join(">", c.GetProperty("chains").EnumerateArray().Select(x => x.GetString()));
            }
            Assert.True(chain.EndsWith("proxy"), $"the core routed example.com through '{chain}', not through the proxy outbound: traffic is not going through the VPN server");
            var during = await PublicAddress(); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"TUN vless: public address {(during != before ? "changed" : "equals the direct one (node exit)")}, example.com chain {chain}{Environment.NewLine}");
        }
        catch (SessionException e) { Assert.Fail($"{e.Kind}: {e.Message} | tail: {string.Join(" / ", e.Tail.TakeLast(8))}"); }
        finally { await session.StopAsync(); }
        Assert.False(Readiness.TunIsUp(tun!), $"the TUN adapter must be released after the stop (waited, released after {session.TunGoneAfterMs} ms)");
        var after = await PublicAddress(); Assert.True(after == before, "after the stop the machine must reach the internet directly again");
        Assert.Equal(0, CoreProcessesRunning(bundle.Directory));
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"TUN vless: up in {upMs} ms, adapter gone {session.TunGoneAfterMs} ms after stop{Environment.NewLine}");
    }
}
