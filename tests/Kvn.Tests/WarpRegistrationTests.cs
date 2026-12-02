using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The live tests register a real, anonymous WARP account at Cloudflare (what the app does at the first start): they run only with KVN_WARP_LIVE=1, so the full suite does not create accounts on every run.
public sealed class WarpLiveRealCoreFactAttribute : FactAttribute
{
    public WarpLiveRealCoreFactAttribute() { if (Environment.GetEnvironmentVariable("KVN_WARP_LIVE") != "1") Skip = "set KVN_WARP_LIVE=1 to register a real WARP account (anonymous, free)"; else if (!RealData.Available || !File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"))) Skip = "no real core bundle or real test data here"; }
}

public sealed class WarpLiveFactAttribute : FactAttribute
{
    public WarpLiveFactAttribute() { if (Environment.GetEnvironmentVariable("KVN_WARP_LIVE") != "1") Skip = "set KVN_WARP_LIVE=1 to register a real WARP account (anonymous, free)"; }
}

[Collection("RealCores")]
public class WarpRegistrationTests
{
    static JsonNode Golden() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "warp_registration.golden.json")))!;

    [Fact]
    public void X25519_equals_the_RFC_7748_vectors_and_Python_cryptography()
    {
        // RFC 7748 section 6.1: Alice's and Bob's keys and the shared secret
        static byte[] H(string hex) => Convert.FromHexString(hex);
        var alice = H("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a"); var bob = H("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        Assert.Equal(H("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a"), X25519.PublicKey(alice)); Assert.Equal(H("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f"), X25519.PublicKey(bob));
        Assert.Equal(H("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742"), X25519.ScalarMult(alice, X25519.PublicKey(bob))); Assert.Equal(X25519.ScalarMult(alice, X25519.PublicKey(bob)), X25519.ScalarMult(bob, X25519.PublicKey(alice)));
        var keys = (JsonArray)Golden()["keys"]!; foreach (var k in keys) Assert.Equal(Convert.FromBase64String(k!["public"]!.ToString()), X25519.PublicKey(Convert.FromBase64String(k["private"]!.ToString())));
        Assert.True(keys.Count >= 60);
    }

    [Fact]
    public void The_registration_body_is_the_same_text_as_Python_writes()
    {
        // found by the live API: «Invalid registration request» for a body that was valid JSON but not the shape the API wants
        var python = Golden()["body"]!.ToString(); Assert.Equal(python, Encoding.UTF8.GetString(WarpApi.RegistrationBody("AAAA", new DateTime(2026, 11, 28, 9, 5, 7, DateTimeKind.Utc), "0123456789abcdef")));
        var live = Encoding.UTF8.GetString(WarpApi.RegistrationBody("AAAA")); Assert.Matches(@"""tos"":""\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.000\+00:00""", live);
    }

    [Fact]
    public void Routes_and_endpoint_hosts_equal_Python()
    {
        var g = Golden();
        foreach (var c in (JsonArray)g["routes"]!)
        {
            var found = ((JsonArray)c!["found"]!).Select(x => x!.ToString()).ToList(); var python = ((JsonArray)c["routes"]!).Select(r => (r![0]!.ToString(), r[1]?.ToString(), (bool)r[2]!)).ToList();
            Assert.Equal(python, WarpApi.Routes(found)); 
        }
        foreach (var h in (JsonArray)g["hosts"]!) Assert.Equal(h!["out"]!.ToString(), WarpMasqueAccount.HostOf(h["in"]?.ToString()));
    }

    /// What really goes onto the wire: the ClientHello that the .NET TLS stack really builds, captured by a loopback listener.
    static async Task<List<int>> Capture(bool fragmented)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; var chunks = new List<byte[]>();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(); var stream = client.GetStream(); var buffer = new byte[16384]; var end = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < end) { using var cts = new CancellationTokenSource(400); try { int n = await stream.ReadAsync(buffer, cts.Token); if (n == 0) break; chunks.Add(buffer[..n]); } catch (OperationCanceledException) { break; } catch (IOException) { break; } }
        });
        try { await WarpApi.ExchangeAsync("127.0.0.1", port, WarpApi.RegistrationBody("AAAA"), fragmented, TimeSpan.FromSeconds(1)); } catch (Exception) { }   // nobody answers the handshake
        await server; listener.Stop();
        var hello = chunks.SelectMany(c => c).ToArray(); var at = Encoding.ASCII.GetString(hello).IndexOf(WarpApi.Host, StringComparison.Ordinal);
        Assert.True(at > 0, "the ClientHello carries the server name"); Assert.Equal(0x16, hello[0]);   // a TLS handshake record
        return new List<int> { chunks.Count, chunks[0].Length, at };
    }

    [Fact]
    public async Task The_ClientHello_goes_out_whole_or_cut_three_bytes_into_the_server_name()
    {
        var plain = await Capture(false); Assert.Equal(1, plain[0]);   // one segment
        var cut = await Capture(true); Assert.Equal(2, cut[0]); Assert.Equal(cut[2] + WarpApi.SplitIntoName, cut[1]);   // two segments, the first ends inside the name
    }

    [Fact]
    public void Routes_are_tried_in_order_and_a_failed_route_does_not_stop_the_next_one_nor_exceed_the_budget()
    {
        var tried = new List<string>(); var dir = Path.Combine(Path.GetTempPath(), "kvn-warpreg-" + Guid.NewGuid().ToString("N")[..8]); var path = Path.Combine(dir, "warp-entry-profile.json");
        try
        {
            // a route that fails, then one the API would answer: the answer has to be one the real API gives, so this uses the shape of the real one only through the live test below; here only the order and the stop rules are proven
            var outcome = WarpRegistration.EnsureAccountAsync(path, () => new[] { "9.9.9.9" }, requester: (address, body, cut, limit, method, p, token, ct) => { tried.Add($"{address ?? "system"}/{cut}"); throw new IOException("reset"); }, budget: TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            Assert.False(outcome.Ok); Assert.Equal(WarpApi.Routes(new[] { "9.9.9.9" }).Select(r => $"{r.Address ?? "system"}/{r.Fragmented}"), tried); Assert.False(File.Exists(path)); Assert.Contains("IOException", outcome.Detail);
            var clock = System.Diagnostics.Stopwatch.StartNew(); tried.Clear();
            var slow = WarpRegistration.EnsureAccountAsync(path, requester: async (a, b, c, limit, m, p, t, ct) => { tried.Add("x"); await Task.Delay(limit, ct); throw new TimeoutException(); }, timeout: TimeSpan.FromSeconds(1), budget: TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            Assert.False(slow.Ok); Assert.True(clock.Elapsed < TimeSpan.FromSeconds(6), $"took {clock.Elapsed}"); Assert.Contains("budget", slow.Detail);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// The whole flow on real data: the real subscription's server carries the app, the direct routes fail (a provider that resets the request), the start goes on WITHOUT the hop, then the account is registered
    /// through the VPN, both files are written, and the app asks for the restart that enters through the hop.
    [WarpLiveRealCoreFact]
    public async Task Live_service_connects_without_the_hop_registers_through_the_VPN_and_asks_for_the_restart()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-warpsvc-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json")); var warp = Path.Combine(d, "warp"); Directory.CreateDirectory(warp);
        // the direct routes fail like on a blocking provider; everything after that is real
        try
        {
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("t", srv.Url);
            var server = lib.State.Servers.First(x => Kvn.Domain.ProtocolOwner.Of(x.ToImported().Info) == Kvn.Domain.ProtocolCore.Xray);
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, WarpDirectory = warp, WarpDirectRequester = (a, b, f, l, m, p, t, c) => throw new IOException("the provider reset the request") }; var log = new List<string>(); var notices = new List<string>(); var registered = new TaskCompletionSource();
            svc.Log += e => { lock (log) log.Add(e.Text); }; svc.Notice += n => notices.Add(n); svc.WarpAccountRegistered += () => registered.TrySetResult();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200));
            await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            Assert.Contains(ConnectionService.WarpDirectFailed, notices); lock (log) Assert.Contains(log, l => l.Contains("не зарегистрировать напрямую"));
            var done = await Task.WhenAny(registered.Task, Task.Delay(TimeSpan.FromSeconds(120))); string tail() { lock (log) return string.Join(" | ", log.Where(l => l.Contains("warp-entry")).Select(l => l.Length > 600 ? l[..600] : l)); }
            Assert.True(ReferenceEquals(done, registered.Task), "registration through the VPN did not finish: " + tail());
            var profile = Path.Combine(warp, WarpDelivery.AccountFile); Assert.True(WarpDelivery.AccountFileReady(profile)); Assert.True(WarpDelivery.MasqueFileReady(WarpDelivery.MasqueAccountPath(profile)));
            // the restart the app performs on this event: now the start enters through the real WARP hop with the account the app registered itself, and the real probe asks a real page through it
            await svc.DisconnectAsync(); svc.WarpProbeFirst = TimeSpan.FromSeconds(4); svc.WarpProbeRetry = TimeSpan.FromSeconds(6); lock (log) log.Clear();
            await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State); lock (log) Assert.Contains(log, l => l.Contains("аккаунт WARP готов"));
            var end = DateTime.UtcNow.AddSeconds(90); string? verdict = null;
            while (DateTime.UtcNow < end && verdict is null) { await Task.Delay(1000); lock (log) verdict = log.FirstOrDefault(l => l.Contains("проверка: трафик через вход WARP")); }
            Assert.True(verdict is not null, "the real probe gave no verdict: " + tail()); Assert.Contains("проходит", verdict);
            await svc.DisconnectAsync();
        }
        finally { try { Directory.Delete(d, true); } catch (IOException) { } }
    }

    [WarpLiveFact]
    public async Task Live_the_real_API_registers_a_WireGuard_account_over_the_plain_and_the_cut_route_and_a_MASQUE_account()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-warplive-" + Guid.NewGuid().ToString("N")[..8]); var plain = Path.Combine(dir, "plain", "warp-entry-profile.json"); var cut = Path.Combine(dir, "cut", "warp-entry-profile.json");
        try
        {
            var p = await WarpRegistration.EnsureAccountAsync(plain);
            if (!p.Ok)
            {
                // Cloudflare limits registrations per address (HTTP 429): the answer still proves that the TLS handshake of the plain AND of the cut route completed and the API was reached; the registration itself stays unproven here
                Assert.Contains("429", p.Detail); var cutOnly = await Assert.ThrowsAsync<InvalidOperationException>(() => WarpApi.ExchangeAsync(null, WarpApi.RegistrationBody(Convert.ToBase64String(X25519.PublicKey(X25519.NewPrivateKey()))), true, TimeSpan.FromSeconds(8))); Assert.Contains("429", cutOnly.Message);
                return;
            }
            Assert.Equal("api", p.Route); Assert.True(WarpDelivery.AccountFileReady(plain));
            // only the cut route is allowed: the real API has to accept a handshake that arrives in two segments
            var c = await WarpRegistration.EnsureAccountAsync(cut, requester: (a, b, f, l, m, pa, t, ct) => f ? WarpApi.ExchangeAsync(a, b, f, l, m, pa, t, ct) : throw new IOException("only the cut route")); Assert.True(c.Ok, $"cut route: {c.Route} {c.Detail}"); Assert.Equal("api-fragmented", c.Route); Assert.True(WarpDelivery.AccountFileReady(cut));
            var a1 = JsonNode.Parse(File.ReadAllText(plain))!; var a2 = JsonNode.Parse(File.ReadAllText(cut))!; Assert.NotEqual(a1["private_key"]!.ToString(), a2["private_key"]!.ToString());
            Assert.Equal(32, Convert.FromBase64String(a1["private_key"]!.ToString()).Length); Assert.True(((JsonArray)a1["peers"]!).Count >= 1); Assert.False(string.IsNullOrEmpty(a1["interface"]!["addresses"]!["v4"]!.ToString()));
            WarpMasqueAccount.ForgetFailure(); var m = await WarpMasqueAccount.EnsureAsync(plain); Assert.True(m.Ok, $"masque: {m.Route} {m.Detail}"); var file = WarpDelivery.MasqueAccountPath(plain); Assert.True(WarpDelivery.MasqueFileReady(file));
            var mq = JsonNode.Parse(File.ReadAllText(file))!; foreach (var key in new[] { "private_key", "endpoint_pub_key", "ipv4", "id", "access_token", "endpoint_h2_v4" }) Assert.False(string.IsNullOrEmpty(mq[key]?.ToString()), key);
            Assert.NotEmpty(Convert.FromBase64String(mq["private_key"]!.ToString())); Assert.Equal("cached", (await WarpMasqueAccount.EnsureAsync(plain)).Route); Assert.Equal("cached", (await WarpRegistration.EnsureAccountAsync(plain)).Route);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
