using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The optional login and password on the local SOCKS5/HTTP ports (owner 2026-12-02). Planner on the real template and a real node; then a REAL session on the real cores: the user-facing ports refuse without the password and
/// carry with it, and the app's own checks keep working through the loopback ports that need none.
[Collection("RealCores")]
public class ProxyAuthTests
{
    static PlanNode RealVless() => PlanNode.From(RealData.ImportAll().First(x => x.source == "vless").node, "auth-vless");

    [RealCoreFact]
    public void Without_a_password_the_plan_has_no_users_and_no_internal_ports_and_with_one_the_two_ports_ask_for_it()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
        var plain = RuntimePlanner.PlanProxy(doc, RealVless(), new SystemPlanEnvironment(bundle, Path.Combine(Path.GetTempPath(), "kvn-auth-" + Guid.NewGuid().ToString("N")[..8])), "default.json");
        Assert.Null(plain["internal_socks_port"]); Assert.Null(plain["internal_http_port"]);
        Assert.DoesNotContain(plain["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>(), i => i["users"] is not null);
        var guarded = RuntimePlanner.PlanProxy(doc, RealVless(), new SystemPlanEnvironment(bundle, Path.Combine(Path.GetTempPath(), "kvn-auth-" + Guid.NewGuid().ToString("N")[..8])) { LocalProxyAuth = ("zapret", "s3cret-pass") }, "default.json");
        var inbounds = guarded["singbox_config"]!["inbounds"]!.AsArray().OfType<JsonObject>().ToList();
        foreach (var tag in new[] { "socks-in", "http-in" }) { var users = inbounds.Single(i => i["tag"]!.ToString() == tag)["users"]!.AsArray().Single()!; Assert.Equal("zapret", users["username"]!.ToString()); Assert.Equal("s3cret-pass", users["password"]!.ToString()); }
        foreach (var tag in new[] { SingboxContracts.InternalSocksTag, SingboxContracts.InternalHttpTag }) { var i = inbounds.Single(x => x["tag"]!.ToString() == tag); Assert.Null(i["users"]); Assert.Equal("127.0.0.1", i["listen"]!.ToString()); }
        var ports = new[] { guarded["socks_port"]!.GetValue<int>(), guarded["http_port"]!.GetValue<int>(), guarded["internal_socks_port"]!.GetValue<int>(), guarded["internal_http_port"]!.GetValue<int>() };
        Assert.Equal(4, ports.Distinct().Count());
    }

    [RealCoreFact]
    public async Task A_real_session_refuses_the_user_ports_without_the_password_and_carries_with_it_and_the_apps_own_checks_still_work()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-auth-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); const string user = "zapret", pass = "s3cret-pass-1";
        var plan = RuntimePlanner.PlanProxy(doc, RealVless(), new SystemPlanEnvironment(bundle, work) { LocalProxyAuth = (user, pass) }, "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
        try
        {
            Assert.NotEqual(session.HttpPort, session.InternalHttpPort); Assert.NotEqual(session.SocksPort, session.InternalSocksPort);
            async Task<string> Get(int port, System.Net.ICredentials? credentials) { using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{port}") { Credentials = credentials }, UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) }; try { using var r = await http.GetAsync("http://example.com/", cts.Token); return $"{(int)r.StatusCode}"; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return "error " + e.GetType().Name; } }
            Assert.NotEqual("200", await Get(session.HttpPort, null));   // no password: 407 or a refused connection, never the page
            Assert.Equal("200", await Get(session.HttpPort, new System.Net.NetworkCredential(user, pass)));
            Assert.NotEqual("200", await Get(session.HttpPort, new System.Net.NetworkCredential(user, "wrong-password")));
            Assert.Equal("200", await Get(session.InternalHttpPort, null));   // the app's own checks
            Assert.NotNull(await Socks5Probe.HttpsAsync(session.SocksPort, user, "wrong-password", "www.google.com", "/generate_204", TimeSpan.FromSeconds(8), cts.Token));   // wrong password: an error text
            Assert.Null(await Socks5Probe.HttpsAsync(session.SocksPort, user, pass, "www.google.com", "/generate_204", TimeSpan.FromSeconds(15), cts.Token));   // right password: reached through the tunnel
            Assert.True((await session.ProbeAsync(ct: cts.Token)).TotalMilliseconds > 0);   // the session's own honest ping goes by the internal port
        }
        finally { await session.StopAsync(); }
    }

    /// One SOCKS5 UDP ASSOCIATE with the right password and one real DNS query (1.1.1.1:53) through it: the answer comes only when UDP is allowed.
    internal static async Task<bool> UdpDnsAnswersAsync(int socksPort, string user, string pass, CancellationToken ct)
    {
        using var tcp = new System.Net.Sockets.TcpClient(); await tcp.ConnectAsync("127.0.0.1", socksPort, ct); var net = tcp.GetStream();
        async Task<byte[]> Read(int n) { var b = new byte[n]; int got = 0; while (got < n) { int r = await net.ReadAsync(b.AsMemory(got, n - got), ct); if (r == 0) throw new IOException("closed"); got += r; } return b; }
        await net.WriteAsync(new byte[] { 5, 1, 2 }, ct); var method = await Read(2); if (method[1] != 2) return false;
        var login = new List<byte> { 1, (byte)user.Length }; login.AddRange(System.Text.Encoding.ASCII.GetBytes(user)); login.Add((byte)pass.Length); login.AddRange(System.Text.Encoding.ASCII.GetBytes(pass)); await net.WriteAsync(login.ToArray(), ct);
        if ((await Read(2))[1] != 0) return false;
        await net.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, ct); var head = await Read(4); if (head[1] != 0) return false;
        byte[] addr = head[3] == 1 ? await Read(6) : head[3] == 4 ? await Read(18) : throw new IOException("domain relay address"); int relayPort = addr[^2] << 8 | addr[^1];
        using var udp = new System.Net.Sockets.UdpClient(); var query = new byte[] { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 1, 0, 1 };
        var packet = new byte[] { 0, 0, 0, 1, 1, 1, 1, 1, 0, 53 }.Concat(query).ToArray(); await udp.SendAsync(packet, packet.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, relayPort));
        var receive = udp.ReceiveAsync(); var done = await Task.WhenAny(receive, Task.Delay(TimeSpan.FromSeconds(6), ct)); return done == receive;
    }

    [RealCoreFact]
    public async Task UDP_through_the_port_with_a_password_is_refused_until_the_person_allows_it()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); const string user = "zapret", pass = "s3cret-pass-2"; var results = new Dictionary<bool, bool>();
        foreach (bool blocked in new[] { true, false })
        {
            var work = Path.Combine(Path.GetTempPath(), "kvn-authudp-" + Guid.NewGuid().ToString("N")[..8]);
            var plan = RuntimePlanner.PlanProxy(doc, RealVless(), new SystemPlanEnvironment(bundle, work) { LocalProxyAuth = (user, pass), LocalProxyBlocksUdp = blocked }, "default.json");
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token); await RealLine.AnswersAsync(session, cts.Token);
            try { results[blocked] = await UdpDnsAnswersAsync(session.SocksPort, user, pass, cts.Token); } finally { await session.StopAsync(); }
            await Task.Delay(1500);
        }
        Assert.False(results[true], "UDP must be refused while it is not allowed"); Assert.True(results[false], "UDP must work through the passworded port once the person allows it");
    }
}
