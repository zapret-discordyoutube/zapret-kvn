using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// Phones that use this PC's VPN (owner 2026-12-17). The planner on the real template and a real node; then a REAL session on the real cores: the phones' port carries a paired login
/// (TCP and UDP), refuses a wrong one, and leaves the person's own ports as they were.
[Collection("RealCores")]
public class PhoneShareTests
{
    static PlanNode RealVless() => PlanNode.From(RealLine.Vless(), "phones-vless");
    static string Work() => Path.Combine(Path.GetTempPath(), "kvn-phones-" + Guid.NewGuid().ToString("N")[..8]);

    [RealCoreFact]
    public void Without_phones_the_plan_has_no_phones_inbound_and_with_them_one_socks_inbound_on_all_addresses_with_a_login_each()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var plain = RuntimePlanner.PlanTun(doc, RealVless(), new SystemPlanEnvironment(bundle, Work()), "default.json");
        Assert.Null(plain["phones_port"]); Assert.DoesNotContain(plain["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>(), i => i["tag"]?.ToString() == SingboxContracts.PhonesInboundTag);
        var a = PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow); var b = PhoneShare.NewLogin("", DateTimeOffset.UtcNow);
        var shared = RuntimePlanner.PlanTun(doc, RealVless(), new SystemPlanEnvironment(bundle, Work()) { PhoneLogins = new[] { (a.User, a.Password), (b.User, b.Password) } }, "default.json");
        var inbound = shared["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>().Single(i => i["tag"]!.ToString() == SingboxContracts.PhonesInboundTag);
        Assert.Equal("socks", inbound["type"]!.ToString()); Assert.Equal("0.0.0.0", inbound["listen"]!.ToString());
        Assert.Equal(new[] { a.User, b.User }, inbound["users"]!.AsArray().Select(u => u!["username"]!.ToString()));
        int port = shared["phones_port"]!.GetValue<int>(); Assert.Equal(port, inbound["listen_port"]!.GetValue<int>());
        Assert.NotEqual(port, shared["socks_port"]!.GetValue<int>()); Assert.NotEqual(port, shared["http_port"]!.GetValue<int>());
        Assert.DoesNotContain(shared["singbox_config"]!["route"]!["rules"]!.AsArray().OfType<JsonObject>(), r => r["inbound"]?.ToJsonString().Contains(SingboxContracts.PhonesInboundTag) == true);   // nothing refuses the phones' UDP
    }

    [RealCoreFact]
    public async Task A_real_session_carries_a_paired_phone_over_TCP_and_UDP_and_refuses_a_wrong_login()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Work(); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var phone = PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow); var spare = PhoneShare.NewLogin("", DateTimeOffset.UtcNow);
        // The person's own ports have a password with UDP refused: the phones' port must not inherit that.
        var env = new SystemPlanEnvironment(bundle, work) { PhoneLogins = PhoneShare.CoreLogins(new[] { phone }, spare, 5), LocalProxyAuth = ("zapret", "own-pass-1"), LocalProxyBlocksUdp = true };
        var plan = RuntimePlanner.PlanProxy(doc, RealVless(), env, "default.json"); int port = plan["phones_port"]!.GetValue<int>();
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        try
        {
            Assert.Null(await Socks5Probe.HttpsAsync(port, phone.User, phone.Password, "www.google.com", "/generate_204", TimeSpan.FromSeconds(15), cts.Token));   // the paired phone reaches the internet through the tunnel
            Assert.Null(await Socks5Probe.HttpsAsync(port, spare.User, spare.Password, "www.google.com", "/generate_204", TimeSpan.FromSeconds(15), cts.Token));   // the spare works at once: the next phone needs no reconnect
            Assert.NotNull(await Socks5Probe.HttpsAsync(port, phone.User, "wrong-password", "www.google.com", "/generate_204", TimeSpan.FromSeconds(8), cts.Token));
            Assert.True(await ProxyAuthTests.UdpDnsAnswersAsync(port, phone.User, phone.Password, cts.Token));   // calls and games: UDP goes through
            Assert.False(await ProxyAuthTests.UdpDnsAnswersAsync(session.SocksPort, "zapret", "own-pass-1", cts.Token));   // the person's own port keeps its rule
        }
        finally { await session.StopAsync(); }
    }

    /// A public IPv6 address through a row without IPv6 is refused in the SOCKS5 answer itself, before «success» (the owner's phone, 2026-12-25: Tailscale in it was told «connected» and cut 29 times a minute, so it never
    /// tried IPv4). The same for the port of the other devices and for the port of the programs of this PC.
    [RealCoreFact]
    public async Task The_real_core_refuses_public_IPv6_before_it_says_connected()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Work(); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var phone = PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow); var env = new SystemPlanEnvironment(bundle, work) { PhoneLogins = new[] { (phone.User, phone.Password) }, DeviceLogin = ("tv", "device-pass-1") };
        var plan = RuntimePlanner.PlanProxy(doc, RealVless(), env, "default.json"); int phones = plan["phones_port"]!.GetValue<int>();
        int devices = plan["singbox_config"]!["inbounds"]!.AsArray().Single(i => i!["tag"]!.ToString() == SingboxContracts.DevicesInboundTag)!["listen_port"]!.GetValue<int>();
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token);
        try
        {
            foreach (var (port, user, password) in new[] { (phones, phone.User, phone.Password), (devices, "tv", "device-pass-1"), (session.SocksPort, "", "") })
                Assert.NotEqual(0, await ReplyAsync(port, user, password, System.Net.IPAddress.Parse("2606:b740:49::101"), cts.Token));   // the address of controlplane.tailscale.com from the phone's log
        }
        finally { await session.StopAsync(); }
    }

    /// The reply code of a SOCKS5 CONNECT to port 443 of an address; the first bytes of the request go with it, as a client in a hurry sends them. 0 = connected.
    static async Task<int> ReplyAsync(int port, string user, string password, System.Net.IPAddress address, CancellationToken ct)
    {
        using var client = new System.Net.Sockets.TcpClient(); await client.ConnectAsync(System.Net.IPAddress.Loopback, port, ct); var stream = client.GetStream(); var two = new byte[2];
        await stream.WriteAsync(new byte[] { 5, 1, (byte)(user.Length > 0 ? 2 : 0) }, ct); await stream.ReadExactlyAsync(two, ct); Assert.Equal(user.Length > 0 ? 2 : 0, two[1]);
        if (user.Length > 0) { var u = System.Text.Encoding.ASCII.GetBytes(user); var p = System.Text.Encoding.ASCII.GetBytes(password); await stream.WriteAsync(new byte[] { 1, (byte)u.Length }.Concat(u).Append((byte)p.Length).Concat(p).ToArray(), ct); await stream.ReadExactlyAsync(two, ct); Assert.Equal(0, two[1]); }
        await stream.WriteAsync(new byte[] { 5, 1, 0, 4 }.Concat(address.GetAddressBytes()).Append((byte)1).Append((byte)187).ToArray(), ct); await stream.ReadExactlyAsync(two, ct); return two[1];
    }

    /// The PC side of the live check with a real phone or emulator (run by hand: `KVN_PHONES_HOST_SECONDS=600`): a real session shares a real key on the phones' port of the local network, the firewall rule the app
    /// makes lets the subnet in, and the link of the QR code is written to `KVN_PHONES_LINK_FILE`. The other side is `PcShareLiveInstrumentedTest` on Android.
    [RealCoreFact]
    public async Task Host_a_real_share_for_a_device_of_the_local_network()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("KVN_PHONES_HOST_SECONDS"), out var seconds) || seconds <= 0) return;
        var linkFile = Environment.GetEnvironmentVariable("KVN_PHONES_LINK_FILE") ?? Path.Combine(Path.GetTempPath(), "kvn-phone-link.txt");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Work(); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var phone = PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow);
        var plan = RuntimePlanner.PlanProxy(doc, RealVless(), new SystemPlanEnvironment(bundle, work) { PhoneLogins = new[] { (phone.User, phone.Password) } }, "default.json"); int port = plan["phones_port"]!.GetValue<int>();
        var core = Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"); Assert.Equal("", LanFirewall.Apply(true, new[] { core }, udp: true));
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        try
        {
            var address = LanFirewall.LanAddresses().First();
            File.WriteAllText(linkFile, PhoneShare.Link(address, port, phone, "Компьютер " + Environment.MachineName));
            var seen = new PhonesSeen(); var until = DateTime.UtcNow.AddSeconds(seconds); int phonesSeen = 0;
            while (DateTime.UtcNow < until && phonesSeen == 0)
            {
                await Task.Delay(2000, cts.Token);
                if (session.ClashApiPort > 0)
                {
                    var text = await ClashApi.ConnectionsTextAsync(session.ClashApiPort, cts.Token);
                    if (text is not null)
                    {
                        using var json = System.Text.Json.JsonDocument.Parse(text); seen.Observe(json.RootElement, DateTimeOffset.UtcNow); phonesSeen = seen.Count(DateTimeOffset.UtcNow, 1);
                        if (phonesSeen > 0 && Environment.GetEnvironmentVariable("KVN_PHONES_CONNECTIONS_FILE") is { Length: > 0 } capture) File.WriteAllText(capture, text);   // a real reading with the phone in it, for the fixture
                    }
                }
            }
            Assert.True(phonesSeen > 0, "no device came to the phones' port");   // the other side's traffic really came through this PC, not around it
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(120, seconds)), cts.Token);   // the phone finishes its checks through us
        }
        finally { await session.StopAsync(); LanFirewall.Apply(false, Array.Empty<string>()); try { File.Delete(linkFile); } catch (IOException) { } }
    }

    /// A real `/connections` reading of the win10 share while the emulator used it (2026-12-17; only the phone's connection kept, the other one named our server). Owner: the phone's traffic showed as
    /// «Неизвестная программа» in «Программы сейчас»: it has no program on this PC, it came in on the phones' port.
    [Fact]
    public void A_phones_traffic_is_named_as_the_phone_in_the_programs_and_the_live_flows_and_counted_as_seen()
    {
        using var reading = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "connections-phone.real.json")));
        var programs = new ProcessTrafficCollector().Collect(reading.RootElement, 10);
        Assert.Equal("Телефон · 10.10.10.11", Assert.Single(programs).Exe);
        Assert.Equal("Телефон · 10.10.10.11", Assert.Single(new LiveFlowTracker().Observe(reading.RootElement, 10)).Exe);
        var seen = new PhonesSeen(); seen.Observe(reading.RootElement, DateTimeOffset.UtcNow); Assert.Equal(1, seen.Count(DateTimeOffset.UtcNow, 3));
        Assert.Equal(0, seen.Count(DateTimeOffset.UtcNow.AddHours(25), 3));   // not seen for a day: not counted
    }

    [Fact]
    public void The_cap_counts_the_PC_as_one_device_and_no_header_means_no_cap()
    {
        // The cap vpnbot sends today (owner 2026-12-17 17:24): 5 devices including the PC, so four phones.
        Assert.Equal(4, PhoneShare.Room(0, 5)); Assert.Equal(1, PhoneShare.Room(3, 5)); Assert.Equal(0, PhoneShare.Room(4, 5)); Assert.Equal(0, PhoneShare.Room(6, 5));
        Assert.True(PhoneShare.CanPair(3, 5)); Assert.False(PhoneShare.CanPair(4, 5)); Assert.True(PhoneShare.CanPair(40, null)); Assert.Null(PhoneShare.Room(2, null));
        var phones = Enumerable.Range(1, 4).Select(n => PhoneShare.NewLogin($"Телефон {n}", DateTimeOffset.UtcNow)).ToList(); var spare = PhoneShare.NewLogin("", DateTimeOffset.UtcNow);
        Assert.Equal(4, PhoneShare.CoreLogins(phones, spare, 5).Count);   // full: the spare is left out, a fifth phone cannot connect
        Assert.Equal(4, PhoneShare.CoreLogins(phones.Take(3).ToList(), spare, 5).Count);   // room for one: the spare is in
    }

    /// Client-reports schema 5 as the intake agreed (2026-12-17): `shared_devices` 0..64 only with `key_fp`, only once the intake is live; the record then goes as schema 5.
    [Fact]
    public void Shared_devices_is_sent_only_with_the_key_once_the_intake_takes_it_and_makes_the_record_schema_5()
    {
        bool before = Kvn.Services.Reports.ReportChecks.SharedDevicesLive, v4 = Kvn.Services.Reports.ReportChecks.V4Live;
        try
        {
            Kvn.Services.Reports.ReportChecks.V4Live = true;
            var line = new Kvn.Services.Reports.LineFacts(KeyFp: "0123456789ab", SharedDevices: 2);
            Kvn.Services.Reports.ReportChecks.SharedDevicesLive = false; Assert.False(line.IsValid);   // before the intake is live the field would refuse the whole batch
            Kvn.Services.Reports.ReportChecks.SharedDevicesLive = true; Assert.True(line.IsValid);
            Assert.Equal(2, Kvn.Services.Reports.ReportContract.LineJson(line)["shared_devices"]!.GetValue<int>());
            Assert.False((line with { KeyFp = "" }).IsValid); Assert.False((line with { SharedDevices = 65 }).IsValid); Assert.False((line with { SharedDevices = -1 }).IsValid); Assert.True((line with { SharedDevices = 0 }).IsValid);
            var record = new Kvn.Services.Reports.AttemptRecord("", "", Kvn.Services.Reports.Outcome.Connected, "", "", 1, 1, "", Carrier: "lte", Line: line);
            Assert.Equal(5, record.Schema); Assert.Equal(4, (record with { Line = line with { SharedDevices = null } }).Schema);
        }
        finally { Kvn.Services.Reports.ReportChecks.SharedDevicesLive = before; Kvn.Services.Reports.ReportChecks.V4Live = v4; }
    }

    [Fact]
    public void The_link_carries_the_login_the_address_and_the_name_and_needs_no_escaping_inside()
    {
        var phone = PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow);
        var link = PhoneShare.Link("192.168.1.34", 1392, phone, "Компьютер DESKTOP-KE69EEE");
        Assert.StartsWith($"socks5://{phone.User}:{phone.Password}@192.168.1.34:1392#", link);
        Assert.Equal("Компьютер DESKTOP-KE69EEE", Uri.UnescapeDataString(link[(link.IndexOf('#') + 1)..]));
        Assert.Matches("^phone-[A-Za-z0-9]{6}$", phone.User); Assert.Matches("^[A-Za-z0-9]{20}$", phone.Password);
        var uri = new Uri(link); Assert.Equal($"{phone.User}:{phone.Password}", uri.UserInfo); Assert.Equal(1392, uri.Port);
    }

    [Fact]
    public void The_subscription_header_zapret_devices_is_read_as_the_cap_and_anything_else_is_no_cap()
    {
        // The value all three real subscriptions of the vpnbot test person answer since 2026-12-17 17:43 MSK (checked on the live replies).
        Assert.Equal(5, SubscriptionMetadata.Parse(new Dictionary<string, string> { ["zapret-devices"] = "5" }, "https://example.org/sub").Devices);
        foreach (var bad in new[] { "", "0", "-1", "5 devices", "65", "five" }) Assert.Null(SubscriptionMetadata.Parse(new Dictionary<string, string> { ["zapret-devices"] = bad }, "https://example.org/sub").Devices);
        Assert.Null(SubscriptionMetadata.Parse(new Dictionary<string, string>(), "https://example.org/sub").Devices);
    }

    /// The QR picture of a real-shaped link. Its matrix is pinned by hash AFTER a real decoder (zxing-cpp, `tools/qr_decode_check.py`) read the same text back from the PNG this code wrote;
    /// `KVN_QR_PROOF_DIR` writes the pictures for that check.
    [Fact]
    public void The_QR_code_is_a_valid_PNG_of_the_right_size_and_its_matrix_is_the_one_a_real_decoder_read()
    {
        var texts = new[]
        {
            "socks5://phone-Ab3dEf:Q2w3E4r5T6y7U8i9P2a3@192.168.1.34:1392#%D0%9A%D0%BE%D0%BC%D0%BF%D1%8C%D1%8E%D1%82%D0%B5%D1%80%20DESKTOP-KE69EEE",
            "socks5://phone-Zz9yX8:abcdefghijkmnopqrstu@10.0.0.5:1392#PC",
            "HELLO",
        };
        var proofDir = Environment.GetEnvironmentVariable("KVN_QR_PROOF_DIR");
        var hashes = new List<string>();
        for (int i = 0; i < texts.Length; i++)
        {
            var qr = QrCode.Encode(texts[i]); Assert.Equal(qr.Version * 4 + 17, qr.Size);
            var png = qr.ToPng(4); Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
            if (!string.IsNullOrEmpty(proofDir)) { Directory.CreateDirectory(proofDir); File.WriteAllBytes(Path.Combine(proofDir, $"qr{i}.png"), png); File.WriteAllText(Path.Combine(proofDir, $"qr{i}.txt"), texts[i]); }
            var bits = new System.Text.StringBuilder(); for (int y = 0; y < qr.Size; y++) for (int x = 0; x < qr.Size; x++) bits.Append(qr[x, y] ? '1' : '0');
            hashes.Add($"v{qr.Version}m{qr.Mask}:" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(bits.ToString())))[..16]);
        }
        Assert.Equal(QrGolden, hashes);
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('x', 300)));
    }

    // From the run of 2026-12-17 whose three pictures zxing-cpp 2.x read back exactly (versions 8, 4 and 1: several blocks, one block, the smallest code).
    static readonly string[] QrGolden = { "v8m0:5C93A9300435AB9B", "v4m6:F22D678DEF1A20C0", "v1m3:3E46EDC4531321E7" };
}

/// `zero_down` (owner 2026-12-17, contract with the intake the same night): a destination network the line cannot reach while it reaches others. A REAL session on a real key: three TCP flows through the
/// tunnel to blackhole.webpagetest.org:443 (a public host that drops every SYN, so the exit's connect goes unanswered like at tidiligent; a special network like TEST-NET is never reported, the intake refuses it)
/// while a real download goes through the same line; the tracker reads the real `/connections`
/// every two seconds, the way the app does. `KVN_ZERODOWN_CAPTURE` keeps the last reading as a fixture.
[Collection("RealCores")]
public class ZeroDownTests
{
    [RealCoreFact]
    public async Task A_network_the_exit_cannot_reach_is_found_next_to_a_working_download_and_only_it()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-zd-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var node = PlanNode.From(RealLine.Vless(), "zd-vless");
        var plan = RuntimePlanner.PlanProxy(doc, node, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        var silent = new List<System.Net.Sockets.TcpClient>();
        var hole = (await System.Net.Dns.GetHostAddressesAsync("blackhole.webpagetest.org")).First(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).GetAddressBytes();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var tcp = new System.Net.Sockets.TcpClient(); await tcp.ConnectAsync("127.0.0.1", session.SocksPort, cts.Token); var s = tcp.GetStream();
                await s.WriteAsync(new byte[] { 5, 1, 0 }, cts.Token); var b = new byte[2]; await s.ReadExactlyAsync(b, cts.Token);
                await s.WriteAsync(new byte[] { 5, 1, 0, 1, hole[0], hole[1], hole[2], hole[3], 1, 187 }, cts.Token); var r = new byte[10]; await s.ReadExactlyAsync(r, cts.Token);
                await s.WriteAsync(new byte[400], cts.Token);   // the start of a request: the flow has sent something, like a browser's TLS hello
                silent.Add(tcp);
            }
            using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(30) };
            // the app's own speed-check file (our exits cut the public speed-test services), first 2 MB only
            async Task<byte[]> Download() { using var request = new HttpRequestMessage(HttpMethod.Get, "https://ams.download.datapacket.com/100mb.bin"); request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 1_999_999); using var reply = await http.SendAsync(request, cts.Token); return await reply.Content.ReadAsByteArrayAsync(cts.Token); }
            var download = Download();
            var tracker = new Kvn.Services.Reports.ZeroDownTracker(); var facts = new List<Kvn.Services.Reports.ZeroDownFact>(); string last = "";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(30) && facts.Count == 0)
            {
                await Task.Delay(2000, cts.Token);
                var text = await ClashApi.ConnectionsTextAsync(session.ClashApiPort, cts.Token); if (text is null) continue; last = text;
                using var json = System.Text.Json.JsonDocument.Parse(text); facts.AddRange(tracker.Observe(json.RootElement, clock.Elapsed.TotalSeconds));
            }
            if (Environment.GetEnvironmentVariable("KVN_ZERODOWN_CAPTURE") is { Length: > 0 } capture) File.WriteAllText(capture, last);
            Assert.True((await download).Length > 1_000_000, "the working download did not come through the line");
            var fact = Assert.Single(facts);
            Assert.Equal($"{hole[0]}.{hole[1]}.{hole[2]}.0/24", fact.Net); Assert.Equal(443, fact.Port); Assert.Equal(3, fact.Flows); Assert.InRange(fact.SilentSec, 10, 60);
            Assert.Equal(3, fact.SeenFlows);   // seen_flows: every flow to the network in the window, here only the three silent ones (the download goes to another network)
            Assert.True(tracker.AliveDestinations(fact.Net) >= 1);
            // the record in the intake's shape (zero_down schema 1): exactly these keys, nothing that names a site or a whole address
            var record = new Kvn.Services.Reports.ZeroDownRecord(Kvn.Services.Reports.ReportContract.NewReportId(), new Kvn.Services.Reports.ServerRef("srv_0123456789ab", "vless"), "0123456789ab", "", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 60, tracker.AliveDestinations(fact.Net), facts, "0.9.46");
            Assert.True(record.IsValid);
            var item = record.Json("i_0123456789abcdef0123456789abcdef", "zapret-kvn", "windows", "direct");
            Assert.Equal(new[] { "alive_dests", "app", "dests", "install_id", "key_fp", "kind", "observed_at", "product", "report_id", "schema", "sent_via", "server_id", "window_s" }, item.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal("{\"net\":\"" + fact.Net + "\",\"port\":443,\"flows\":3,\"silent_s\":" + fact.SilentSec + ",\"seen_flows\":3}", item["dests"]![0]!.ToJsonString());
        }
        finally { foreach (var t in silent) t.Dispose(); await session.StopAsync(); }
    }

    [Fact]
    public void Only_the_network_leaves_the_device()
    {
        Assert.Equal("8.8.8.0/24", Kvn.Services.Reports.ZeroDownTracker.NetOf("8.8.8.8"));
        Assert.Equal("2001:4860:4860::/48", Kvn.Services.Reports.ZeroDownTracker.NetOf("2001:4860:4860::8888"));
        // the intake refuses the whole batch for these: never reported
        foreach (var special in new[] { "203.0.113.77", "192.0.2.10", "10.1.2.3", "192.168.1.2", "172.20.0.1", "100.68.221.46", "127.0.0.1", "169.254.1.1", "198.18.0.1", "224.0.0.1", "2001:db8:1:2::5", "fd00::1", "fe80::1", "::1" })
            Assert.Equal("", Kvn.Services.Reports.ZeroDownTracker.NetOf(special));
        Assert.Equal("57.130.3.0/24", Kvn.Services.Reports.ZeroDownTracker.NetOf("::ffff:57.130.3.52"));
        Assert.Equal("", Kvn.Services.Reports.ZeroDownTracker.NetOf("fra.download.datapacket.com"));
    }
}
