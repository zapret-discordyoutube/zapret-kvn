using System.Net;
using System.Text.Json.Nodes;
using Kvn.Link;
using Xunit;
namespace Kvn.Tests;

/// The PC's side as the program runs it, with a phone that is the same protocol called by hand over real TLS.
public class DeviceLinkHubTests
{
    sealed class Desk : IAsyncDisposable
    {
        public List<LinkPeer> Peers = new(); public bool Allow = true; public List<string> Done = new(); public LinkPairingSession? Session; public LinkHub Hub;
        public Desk()
        {
            Hub = new LinkHub(new LinkHost(LinkIdentity.Load(LinkIdentity.Create()), () => "Компьютер", "test", () => { lock (this) return Peers.ToList(); }, p => { lock (this) Peers = p.ToList(); }, () => Allow,
                (peer, m, a) => { Done.Add(m); return Task.FromResult<JsonNode?>(new JsonObject { ["for"] = peer.Name }); }, () => new[] { IPAddress.Loopback }, _ => { }));
            Hub.PairingStarted += s => Session = s; Hub.Start(IPAddress.Loopback, 0, 0);
        }
        public ValueTask DisposeAsync() => Hub.DisposeAsync();
    }

    sealed class Handset(byte[]? key = null)
    {
        public readonly System.Security.Cryptography.X509Certificates.X509Certificate2 Key = LinkIdentity.Load(key ?? LinkIdentity.Create()); public LinkPairing Machine = null!; public LinkConnection Line = null!; public string Id => LinkIdentity.IdOf(Key);
        public async Task CallAsync(Desk desk) { Line = await LinkConnection.CallAsync(new IPEndPoint(IPAddress.Loopback, desk.Hub.Port), Key, new LinkHello("Pixel", "android", "test"), desk.Hub.Id, default); Machine = new LinkPairing(true, Id, desk.Hub.Id); Line.OnPairing = m => { lock (Machine) if (Machine.Handle(m) is { } a) _ = Line.SendAsync(a); }; _ = Line.RunAsync(); }
    }
    static async Task Until(Func<bool> done) { for (var c = System.Diagnostics.Stopwatch.StartNew(); c.Elapsed < TimeSpan.FromSeconds(60) && !done();) await Task.Delay(10); Assert.True(done()); }
    static async Task<string> Refused(Task<JsonNode?> ask) => (await Assert.ThrowsAsync<LinkRefusedException>(() => ask)).Code;

    [Fact]
    public async Task A_stranger_pairs_by_digits_only_while_the_page_is_open_and_then_commands()
    {
        await using var desk = new Desk(); var phone = new Handset(); await phone.CallAsync(desk); Assert.Equal("unpaired", await Refused(phone.Line.AskAsync("state.get")));
        await phone.Line.SendAsync(phone.Machine.Start()); await Until(() => phone.Machine.Status == PairingStatus.Failed); Assert.Null(desk.Session);
        desk.Hub.Visible = true; await phone.CallAsync(desk); await phone.Line.SendAsync(phone.Machine.Start()); await Until(() => desk.Session?.Status == PairingStatus.Compare && phone.Machine.Status == PairingStatus.Compare); Assert.Equal(desk.Session!.Digits, phone.Machine.Digits);
        await phone.Line.SendAsync(phone.Machine.Confirm()!); Assert.False(desk.Hub.IsOnline(phone.Id)); desk.Session.Confirm(); await Until(() => desk.Hub.IsOnline(phone.Id) && phone.Machine.Status == PairingStatus.Paired);
        Assert.Equal("Pixel", (await phone.Line.AskAsync("vpn.on"))!["for"]!.GetValue<string>()); Assert.Equal("Pixel", Assert.Single(desk.Peers).Name);
        desk.Allow = false; Assert.Equal("denied", await Refused(phone.Line.AskAsync("vpn.off"))); await phone.Line.AskAsync("state.get"); Assert.Equal(new[] { "vpn.on", "state.get" }, desk.Done);
    }

    [Fact]
    public async Task A_paired_phone_comes_back_by_its_key_and_a_forgotten_one_does_not()
    {
        await using var desk = new Desk(); var key = LinkIdentity.Create(); var phone = new Handset(key); var invite = desk.Hub.NewInvite(); var secret = invite.Split("&s=")[1].Split('&')[0]; Assert.True(invite.Length <= 213, "не войдёт в QR-код версии 10");
        await phone.CallAsync(desk); await phone.Line.SendAsync(phone.Machine.Start(secret)); await Until(() => desk.Hub.IsOnline(phone.Id) && phone.Machine.Status == PairingStatus.Paired);
        await phone.Line.DisposeAsync(); await Until(() => !desk.Hub.IsOnline(phone.Id));
        var again = new Handset(key); await again.CallAsync(desk); await Until(() => desk.Hub.IsOnline(again.Id)); again.Line.OnRequest = (m, _) => Task.FromResult<JsonNode?>("телефон: " + m); Assert.Equal("телефон: vpn.off", (await desk.Hub.AskAsync(again.Id, "vpn.off"))!.GetValue<string>());
        var heard = new List<string>(); again.Line.OnEvent = (what, _) => { lock (heard) heard.Add(what); }; desk.Hub.Tell("live", new JsonObject(), live: true); Assert.False(desk.Hub.Watched);
        await again.Line.AskAsync("state.watch", new JsonObject { ["on"] = true }); Assert.True(desk.Hub.Watched); desk.Hub.Tell("live", new JsonObject(), live: true); desk.Hub.Tell("state", new JsonObject()); await Until(() => { lock (heard) return heard.Count == 2; });
        desk.Hub.Forget(again.Id); await Until(() => !desk.Hub.IsOnline(again.Id)); Assert.Empty(desk.Peers); await again.CallAsync(desk); Assert.Equal("unpaired", await Refused(again.Line.AskAsync("state.get")));
        await Assert.ThrowsAsync<IOException>(() => desk.Hub.AskAsync(again.Id, "state.get"));
    }

    [Fact]
    public void The_codes_of_the_screen()
    {
        Assert.Equal("kvnlink://pair?id=x&s=y&p=47814&a=192.168.1.2,192.168.137.1", LinkInvite.Text("x", "y", 47814, new[] { IPAddress.Parse("192.168.1.2"), IPAddress.Parse("192.168.137.1") }));
        Assert.Equal(@"WIFI:T:WPA;S:PC 12\;a;P:p\:\\w;;", WifiCode.Text("PC 12;a", @"p:\w"));
    }
}
