using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// The subscription link follows the bot (`LinkDevices`, contract with the owner of the links of 2026-12-21). A stand-in on loopback answers as the contract says, over real TLS and with a real recorded
/// subscription body. The live service is asked by `LinkDevicesLiveTests` (the test person of vpnbot).
[Collection("LinkDevices")]
public class LinkDevicesTests : IDisposable
{
    public LinkDevicesTests() => LinkDevices.Live = true;
    public void Dispose() => LinkDevices.Live = true;

    static string Token() => Convert.ToHexString(Guid.NewGuid().ToByteArray()) + "abcdef0123456789";

    sealed class Service : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0); readonly CancellationTokenSource _stop = new(); readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _cert = ShareCert.MakeSelfSigned(); readonly byte[] _body;
        public readonly ConcurrentDictionary<string, List<(string Product, int Slot, string Path)>> People = new(); public readonly ConcurrentDictionary<string, string> Devices = new(); public readonly ConcurrentQueue<string> Seen = new();
        public string Origin => $"https://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}"; public bool AccessLost, Full, Forgets; public string Header = "zapret-vpn-service: 1\r\n";
        public Service(byte[] body) { _body = body; _listener.Start(); _ = Task.Run(LoopAsync); }
        public string NewLink(string person, string product = "vless", int slot = 0)
        {
            var path = product == "mihomo" ? $"/mihomo/v1/{Token()}/config.yaml" : $"/{product}/v1/p{person}{slot}00000/{Token()}"; var links = People.GetOrAdd(person, _ => new()); lock (links) { links.RemoveAll(l => l.Product == product && l.Slot == slot); links.Add((product, slot, path)); } return Origin + path;
        }
        async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client; try { client = await _listener.AcceptTcpClientAsync(_stop.Token); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using var c = client; try
                    {
                        using var tls = new SslStream(c.GetStream(), false); await tls.AuthenticateAsServerAsync(_cert); var buffer = new byte[8192]; var text = "";
                        while (!text.Contains("\r\n\r\n") || text.Length < text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4 + LengthOf(text)) { int n = await tls.ReadAsync(buffer); if (n == 0) return; text += Encoding.UTF8.GetString(buffer, 0, n); }
                        var (status, type, body) = Answer(text); await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Type: {type}\r\n{Header}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n")); await tls.WriteAsync(body); await tls.FlushAsync();
                    }
                    catch (Exception) { }
                });
            }
        }
        static int LengthOf(string text) => text.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) is { } l ? int.Parse(l[15..]) : 0;
        (int, string, byte[]) Answer(string text)
        {
            var first = text.Split("\r\n")[0].Split(' '); var path = first[1]; var bearer = text.Split("\r\n").FirstOrDefault(l => l.StartsWith("Authorization: Bearer "))?[22..] ?? ""; Seen.Enqueue(first[0] + " " + path);
            (int, string, byte[]) Json(int status, string json) => (status, "application/json", Encoding.UTF8.GetBytes(json));
            string? PersonOf(string p) => People.FirstOrDefault(x => { lock (x.Value) return x.Value.Any(l => l.Path == p); }).Key;
            if (path == "/devices/v1/bind")
            {
                var o = JsonNode.Parse(text[(text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..])!; Assert.Equal(new[] { "link", "platform", "schema" }, o.AsObject().Select(kv => kv.Key).Order());   // nothing else leaves the PC
                Assert.DoesNotContain("#", o["link"]!.ToString()); if (Full) return Json(409, "{\"reason\":\"device_limit\"}"); var person = PersonOf(new Uri(o["link"]!.ToString()).AbsolutePath); if (person is null) return Json(401, "{\"reason\":\"link_not_current\"}");
                var credential = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'); Devices[credential] = person; return Json(200, $"{{\"schema\":1,\"credential\":\"{credential}\",\"device\":\"1\"}}");
            }
            if (path == "/devices/v1/links")
            {
                if (!Devices.TryGetValue(bearer, out var person)) return Json(401, Forgets ? "{\"reason\":\"unknown\"}" : "{\"reason\":\"revoked\"}"); if (AccessLost) return Json(403, "{\"reason\":\"access_lost\"}");
                var links = People[person]; lock (links) return Json(200, new JsonObject { ["schema"] = 1, ["links"] = new JsonArray(links.Select(l => (JsonNode)new JsonObject { ["product"] = l.Product, ["slot"] = l.Slot, ["url"] = Origin + l.Path + "#%D0%9C%D0%BE%D0%B9%20VPN" }).ToArray()) }.ToJsonString());
            }
            return PersonOf(path) is not null && !AccessLost ? (200, "text/plain", _body) : (404, "text/plain", Encoding.ASCII.GetBytes("bearer_not_found"));
        }
        public void Dispose() { _stop.Cancel(); _listener.Stop(); _cert.Dispose(); }
    }

    static Library NewLibrary(string file) { var fetch = new SubscriptionService(); fetch.Http.TestCertificateValidation = (_, _, _, _) => true; return new Library(new StateStore(file), fetch); }
    static string StateFile() { var d = Path.Combine(Path.GetTempPath(), "kvn-links-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return Path.Combine(d, "state.dat"); }

    [RealDataFact]
    public async Task A_link_changed_in_the_bot_is_taken_by_itself_and_the_servers_stay()
    {
        using var service = new Service(RealData.Body("vless")); var file = StateFile(); var lib = NewLibrary(file); var old = service.NewLink("A"); var sub = await lib.AddSubscriptionAsync("наша", old);
        Assert.Single(service.Devices); int servers = lib.State.Servers.Count; Assert.True(servers > 0);
        lib.Flush(); var fresh = service.NewLink("A"); lib = NewLibrary(file); sub = lib.State.Subscriptions.Single();   // after a restart too: the credential is in the encrypted state
        Assert.DoesNotContain(service.Devices.Keys.Single(), Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        var outcome = await lib.UpdateSubscriptionAsync(sub.Id); Assert.True(outcome.Success); Assert.Equal(fresh, LinkDevices.Bare(sub.Url)); Assert.DoesNotContain(old, sub.FallbackUrls); Assert.Equal(servers, lib.State.Servers.Count); Assert.Equal(0, outcome.Removed);
        Assert.Single(service.Devices);   // no second device in the person's list
    }

    [RealDataFact]
    public async Task A_foreign_subscription_is_never_told_and_never_replaced()
    {
        using var ours = new Service(RealData.Body("vless")); using var foreign = new Service(RealData.Body("vless")) { Header = "" }; var lib = NewLibrary(StateFile());   // the same shape of the address, but not our service's header
        await lib.AddSubscriptionAsync("наша", ours.NewLink("A")); var other = await lib.AddSubscriptionAsync("чужая", foreign.NewLink("B")); var before = other.Url; await lib.UpdateSubscriptionAsync(other.Id);
        Assert.DoesNotContain(foreign.Seen, s => s.Contains("/devices/")); Assert.Equal(before, other.Url); Assert.DoesNotContain(ours.Seen, s => s.Contains(new Uri(before).AbsolutePath)); Assert.Empty(foreign.Devices);
    }

    [RealDataFact]
    public async Task Two_subscriptions_of_one_person_are_one_device_and_a_familys_are_two()
    {
        using var service = new Service(RealData.Body("vless")); var lib = NewLibrary(StateFile()); var first = await lib.AddSubscriptionAsync("vless", service.NewLink("A")); var second = await lib.AddSubscriptionAsync("naive", service.NewLink("A", "naive"));
        Assert.Single(service.Devices); Assert.Equal(first.DeviceCredential, second.DeviceCredential);
        var family = await lib.AddSubscriptionAsync("семья", service.NewLink("B")); Assert.Equal(2, service.Devices.Count); Assert.NotEqual(first.DeviceCredential, family.DeviceCredential);
        var fresh = service.NewLink("B"); await lib.UpdateSubscriptionAsync(family.Id); Assert.Equal(fresh, LinkDevices.Bare(family.Url)); var mine = first.Url; await lib.UpdateSubscriptionAsync(first.Id); Assert.Equal(mine, first.Url);
    }

    [RealDataFact]
    public async Task A_device_taken_off_in_the_bot_does_not_bind_itself_again_and_says_what_to_do_when_the_link_dies()
    {
        using var service = new Service(RealData.Body("vless")); var lib = NewLibrary(StateFile()); var sub = await lib.AddSubscriptionAsync("наша", service.NewLink("A")); service.Devices.Clear();
        await lib.UpdateSubscriptionAsync(sub.Id); await lib.UpdateSubscriptionAsync(sub.Id); Assert.Empty(service.Devices); Assert.Equal("", sub.DeviceCredential);   // the working link goes on working
        service.NewLink("A"); var error = await Assert.ThrowsAsync<SubscriptionFetchException>(() => lib.UpdateSubscriptionAsync(sub.Id)); Assert.Equal(LinkDevices.BindAgain, error.Message); Assert.NotEmpty(lib.State.Servers);
    }

    [RealDataFact]
    public async Task A_device_the_service_forgot_binds_itself_again_by_the_link_that_works()
    {
        using var service = new Service(RealData.Body("vless")) { Forgets = true }; var lib = NewLibrary(StateFile()); var sub = await lib.AddSubscriptionAsync("наша", service.NewLink("A") + "#VPN"); var before = sub.DeviceCredential; Assert.NotEqual("", before); service.Devices.Clear();
        // an answer that is late on a loaded PC is «later» for the program, and the next refresh asks again (gate of 1.1.4, 2027-01-01)
        async Task Refreshed(Func<bool> done) { var wait = System.Diagnostics.Stopwatch.StartNew(); do await lib.UpdateSubscriptionAsync(sub.Id); while (!done() && wait.Elapsed < TimeSpan.FromSeconds(60)); }
        await Refreshed(() => service.Devices.Count > 0); Assert.Single(service.Devices); Assert.NotEqual(before, sub.DeviceCredential); Assert.Equal(service.Devices.Keys.Single(), sub.DeviceCredential);
        var fresh = service.NewLink("A"); await Refreshed(() => LinkDevices.Bare(sub.Url) == fresh); Assert.Equal(fresh, LinkDevices.Bare(sub.Url)); Assert.Single(service.Devices);
    }

    [RealDataFact]
    public async Task With_thirty_devices_already_the_subscription_works_on_and_the_door_is_not_knocked_at_every_refresh()
    {
        using var service = new Service(RealData.Body("vless")) { Full = true }; var lib = NewLibrary(StateFile()); var sub = await lib.AddSubscriptionAsync("наша", service.NewLink("A"));
        for (int i = 0; i < 3; i++) Assert.True((await lib.UpdateSubscriptionAsync(sub.Id)).Success);
        Assert.Equal("", sub.DeviceCredential); Assert.Single(service.Seen, s => s.Contains("/devices/v1/bind"));
    }

    [RealDataFact]
    public async Task The_end_of_the_access_is_said_in_words_and_the_servers_stay()
    {
        using var service = new Service(RealData.Body("vless")); var lib = NewLibrary(StateFile()); var sub = await lib.AddSubscriptionAsync("наша", service.NewLink("A")); service.AccessLost = true;
        var error = await Assert.ThrowsAsync<SubscriptionEndedException>(() => lib.UpdateSubscriptionAsync(sub.Id)); Assert.Equal(LinkDevices.AccessEnded, error.Message); Assert.NotEmpty(lib.State.Servers); Assert.NotEqual("", sub.DeviceCredential);
    }

    [RealDataFact]
    public async Task With_the_switch_off_nothing_is_asked()
    {
        LinkDevices.Live = false; using var service = new Service(RealData.Body("vless")); var lib = NewLibrary(StateFile()); var sub = await lib.AddSubscriptionAsync("наша", service.NewLink("A")); await lib.UpdateSubscriptionAsync(sub.Id); Assert.DoesNotContain(service.Seen, s => s.Contains("/devices/"));
    }

    /// The rules against `shared/link-devices-cases.json`, the same file the Android app is held to (`LinkDevicesTest`).
    [Fact]
    public void What_is_ours_how_an_answer_is_read_and_which_link_is_taken_are_as_written_for_both_apps()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "link-devices-cases.json")))!; string? Text(JsonNode c, string key) => c[key]?.ToString();
        foreach (var c in cases["links"]!.AsArray()) { var our = OurLink.Of(Text(c!, "url")); Assert.Equal((Text(c!, "name"), Text(c!, "origin"), Text(c!, "product")), (Text(c!, "name"), our?.Origin, our?.Product)); }
        foreach (var c in cases["answers"]!.AsArray())
        {
            var answer = LinkDevices.Parse(c!["status"]!.GetValue<int>(), Text(c, "body")!); Assert.Equal((Text(c, "name"), Text(c, "reply"), Text(c, "credential") ?? ""), (Text(c, "name"), answer.Reply.ToString(), answer.Credential));
            Assert.Equal(c["links"]!.AsArray().Select(l => l!.ToString()), answer.Links.Select(l => $"{l.Product} {l.Slot}"));
        }
        foreach (var c in cases["choices"]!.AsArray()) Assert.Equal((Text(c!, "name"), Text(c!, "chosen")), (Text(c!, "name"), LinkDevices.Choose(Text(c!, "current")!, c!["slot"]?.GetValue<int>(), c["links"]!.AsArray().Select(l => new DeviceLink(l![0]!.ToString(), l[1]!.GetValue<int>(), l[2]!.ToString())).ToList())?.Url));
    }
}
