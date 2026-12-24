using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// «Раздать VPN» (owner 2026-12-21): the port of the other devices on the real cores, and who is shown as connected, on real readings of the core.
[Collection("RealCores")]
public class ShareVpnTests
{
    static PlanNode RealVless() => PlanNode.From(RealLine.Vless(), "share-vless");
    static string Work() => Path.Combine(Path.GetTempPath(), "kvn-share-" + Guid.NewGuid().ToString("N")[..8]);

    static async Task<int> ThroughAsync(string scheme, int port, NetworkCredential? login, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler { Proxy = new WebProxy($"{scheme}://127.0.0.1:{port}") { Credentials = login }, UseProxy = true, ConnectTimeout = TimeSpan.FromSeconds(10) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { using var r = await client.GetAsync("https://www.google.com/generate_204", ct); return (int)r.StatusCode; }
        catch (HttpRequestException e) { if (e.Message.Contains("407")) return 407; Console.WriteLine($"[share-vpn] {scheme}, {(login is null ? "no login" : login.Password == "wrong" ? "wrong login" : "login")}: {e.HttpRequestError}, {e.GetBaseException().Message} after {clock.ElapsedMilliseconds} ms"); return -1; }   // the real server answers through a real network: a failure must say what it was
    }

    [RealCoreFact]
    public async Task A_device_with_the_login_goes_through_the_VPN_over_HTTP_and_SOCKS5_on_one_port_and_without_it_nowhere()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var work = Work(); var login = LanDevices.NewLogin(DateTimeOffset.UtcNow); var phone = PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow);
        Assert.Matches("^[a-z2-9]{12}$", login.Password);
        var plan = RuntimePlanner.PlanProxy(doc, RealVless(), new SystemPlanEnvironment(bundle, work) { DeviceLogin = (login.User, login.Password), PhoneLogins = new[] { (phone.User, phone.Password) } }, "default.json");
        int port = plan["devices_port"]!.GetValue<int>(); Assert.NotEqual(port, plan["phones_port"]!.GetValue<int>());
        var inbound = plan["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>().Single(i => i["tag"]!.ToString() == SingboxContracts.DevicesInboundTag); Assert.Equal("mixed", inbound["type"]!.ToString()); Assert.Equal("0.0.0.0", inbound["listen"]!.ToString());
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        try
        {
            var good = new NetworkCredential(login.User, login.Password);
            Assert.Equal(204, await ThroughAsync("http", port, good, cts.Token)); Assert.Equal(204, await ThroughAsync("socks5", port, good, cts.Token));
            Assert.Equal(407, await ThroughAsync("http", port, null, cts.Token)); Assert.NotEqual(204, await ThroughAsync("http", port, new(login.User, "wrong"), cts.Token)); Assert.NotEqual(204, await ThroughAsync("socks5", port, null, cts.Token));
        }
        finally { await session.StopAsync(); }
    }

    /// The firewall rule is by program, so with a password on one port the ports without it must stay closed by themselves (found 2026-12-22 before the release: in proxy mode they listened on all addresses).
    [RealCoreFact]
    public async Task The_ports_without_a_password_leave_loopback_only_by_their_own_switch_and_then_serve_the_home_network_only()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var login = LanDevices.NewLogin(DateTimeOffset.UtcNow);
        JsonObject Plan(bool tun, bool open, string work) { var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var env = new SystemPlanEnvironment(bundle, work) { DeviceLogin = (login.User, login.Password) }; return tun ? RuntimePlanner.PlanTun(doc, RealVless(), env, "default.json", shareLan: open) : RuntimePlanner.PlanProxy(doc, RealVless(), env, "default.json", shareLan: open); }
        static string Listen(JsonObject plan, string tag) => plan["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>().Single(i => i["tag"]!.ToString() == tag)["listen"]!.ToString();
        static bool Guarded(JsonObject plan) => plan["singbox_config"]!["route"]!["rules"]!.AsArray()[0] is JsonObject r && r["type"]?.ToString() == "logical" && r["action"]?.ToString() == "reject";
        foreach (var tun in new[] { true, false })
        {
            var closed = Plan(tun, false, Work()); Assert.All(new[] { "socks-in", "http-in" }, t => Assert.Equal("127.0.0.1", Listen(closed, t))); Assert.Equal("0.0.0.0", Listen(closed, SingboxContracts.DevicesInboundTag)); Assert.False(Guarded(closed));
            var opened = Plan(tun, true, Work()); Assert.All(new[] { "socks-in", "http-in" }, t => Assert.Equal("0.0.0.0", Listen(opened, t))); Assert.True(Guarded(opened));
        }
        var work = Work(); var plan = Plan(false, true, work); await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        try { Assert.Equal(204, await ThroughAsync("http", plan["http_port"]!.GetValue<int>(), null, cts.Token)); Assert.Equal(204, await ThroughAsync("socks5", plan["socks_port"]!.GetValue<int>(), null, cts.Token)); }   // the guard lets this PC and private addresses through
        finally { await session.StopAsync(); }
    }

    [RealCoreFact]
    public void Nobody_shares_the_plan_has_no_port_for_devices()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var plain = RuntimePlanner.PlanTun(SingboxContracts.Parse("default.json", RealData.Text("template.json")), RealVless(), new SystemPlanEnvironment(bundle, Work()), "default.json");
        Assert.Null(plain["devices_port"]); Assert.DoesNotContain(plain["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>(), i => i["tag"]?.ToString() == SingboxContracts.DevicesInboundTag);
    }

    /// The reading of the win10 share while the emulator used it (2026-12-17).
    [Fact]
    public void A_device_that_used_the_VPN_is_shown_by_its_address_and_forgotten_after_a_day()
    {
        using var reading = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "connections-phone.real.json"))); using var none = System.Text.Json.JsonDocument.Parse("{\"connections\":[]}");
        var devices = new LanDevices(); var now = DateTimeOffset.UtcNow; devices.Observe(reading.RootElement, now);
        var device = Assert.Single(devices.Snapshot()); Assert.Equal(("10.10.10.11", LanDeviceWay.Phone, 1), (device.Address, device.Way, device.Connections));
        devices.Observe(none.RootElement, now.AddMinutes(5)); device = Assert.Single(devices.Snapshot()); Assert.Equal(0, device.Connections); Assert.Equal("5 мин назад", ShareGuide.Ago(now.AddMinutes(5) - device.LastSeen));
        devices.Observe(none.RootElement, now.AddHours(25)); Assert.Empty(devices.Snapshot());
    }

    [Fact]
    public void This_PC_is_not_a_device_and_a_hotspot_client_is()
    {
        Assert.Null(LanDevices.WayOf("mixed/socks-in", "127.0.0.1")); Assert.Null(LanDevices.WayOf("tun/tun-in", "172.19.0.1")); Assert.Null(LanDevices.WayOf("tun/tun-in", "192.168.137.1"));
        Assert.Equal(LanDeviceWay.Hotspot, LanDevices.WayOf("tun/tun-in", "192.168.137.54")); Assert.Equal(LanDeviceWay.Open, LanDevices.WayOf("http/http-in", "192.168.1.40")); Assert.Equal(LanDeviceWay.Login, LanDevices.WayOf("mixed/lan-devices-in", "192.168.1.40"));
    }

    [Fact]
    public void Every_kind_of_device_has_its_steps_and_what_stands_in_the_way_is_said_with_the_way_out()
    {
        var ready = new ShareFacts(Connected: true, Tun: true, HotspotPossible: true, HotspotOn: false, OpenPorts: false);
        foreach (var kind in ShareKinds.All) { Assert.InRange(ShareGuide.Steps(kind, ready).Count, 4, 5); Assert.Equal("", ShareGuide.Obstacle(kind, ready, hasAddress: true)); }
        Assert.Contains("Включить точку доступа", ShareGuide.Steps(ShareKinds.Wifi, ready)[0]); Assert.Contains("Включить доступ без пароля", ShareGuide.Steps(ShareKinds.Tv, ready)[1]);
        Assert.Contains("VPN на этом компьютере выключен", ShareGuide.Obstacle(ShareKinds.IPhone, ready with { Connected = false }, true)); Assert.Contains("режиме TUN", ShareGuide.Obstacle(ShareKinds.Wifi, ready with { Tun = false }, false)); Assert.True(ShareGuide.NeedsTun(ShareKinds.Wifi, ready with { Tun = false })); Assert.False(ShareGuide.NeedsTun(ShareKinds.Wifi, ready)); Assert.Contains("не подключён", ShareGuide.Obstacle(ShareKinds.Phone, ready, false)); Assert.Equal("", ShareGuide.Obstacle(ShareKinds.Phone, ready with { Connected = false }, true));
        Assert.Contains("Всё устройство работает через VPN", ShareGuide.Steps(ShareKinds.Wifi, ready)[3]); Assert.Contains("режим TUN", ShareGuide.Steps(ShareKinds.Wifi, ready with { Tun = false })[3]);   // no promise of a VPN the proxy mode does not give
        var tv = ready with { OpenPorts = true, PortPassword = true }; Assert.Contains("Пароль для локального прокси", ShareGuide.Obstacle(ShareKinds.Tv, tv, true)); Assert.Equal("", ShareGuide.Obstacle(ShareKinds.IPhone, tv, true));
        // the right card always says something: the fields, the hotspot button, the phone's button, or this
        Assert.Contains("без пароля", ShareGuide.Missing(ShareKinds.Tv, ready, on: true, hasAddress: true)); Assert.Contains("адрес и пароль", ShareGuide.Missing(ShareKinds.IPhone, ready, on: false, hasAddress: true));
        Assert.Contains("домашней сети", ShareGuide.Missing(ShareKinds.Computer, ready, on: true, hasAddress: false)); Assert.Equal("", ShareGuide.Missing(ShareKinds.Computer, ready, on: true, hasAddress: true)); Assert.Equal("", ShareGuide.Missing(ShareKinds.Wifi, ready, on: false, hasAddress: true));
    }
}
