using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Kvn.Link;
using Xunit;
namespace Kvn.Tests;

/// The device link over real sockets and real TLS on this machine; the sums against the shared cases, which Python computed.
public class DeviceLinkTests
{
    static readonly JsonObject Cases = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "device-link-cases.json")))!;
    static readonly CancellationToken Soon = new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token;
    static LinkHello Pc => new("Компьютер", "windows", "test"); static LinkHello Phone => new("Pixel", "android", "test");

    /// Real check 2026-12-25: an old code is refused with the same frame as a person refuses, and the other side said «отказались».
    [Fact]
    public void A_refused_code_is_said_to_be_old()
    {
        var byCode = new LinkPairing(true, new string('1', 64), new string('2', 64)); byCode.Start("0123456789abcdef0123456789abcdef"); byCode.Handle(new JsonObject { ["t"] = "pair.no" }); Assert.Contains("устарел", byCode.Why);
        var byDigits = new LinkPairing(true, new string('1', 64), new string('2', 64)); byDigits.Start(); byDigits.Handle(new JsonObject { ["t"] = "pair.no" }); Assert.Contains("отказались", byDigits.Why);
    }

    [Fact]
    public void The_sums_are_the_ones_of_the_shared_cases()
    {
        foreach (var c in Cases["codes"]!.AsArray()) { string S(string k) => c![k]!.GetValue<string>(); Assert.Equal(S("commit"), LinkCode.Commit(S("caller_nonce"))); Assert.Equal(S("digits"), LinkCode.Digits(S("caller"), S("listener"), S("caller_nonce"), S("listener_nonce"))); }
        foreach (var c in Cases["proofs"]!.AsArray()) { string S(string k) => c![k]!.GetValue<string>(); Assert.Equal(S("proof"), LinkCode.QrProof(S("secret"), S("caller"), S("listener"))); }
        foreach (var c in Cases["rights"]!.AsArray()) Assert.Equal(c!["refusal"]?.GetValue<string>(), LinkRights.Refusal(c["method"]!.GetValue<string>(), c["paired"]!.GetValue<bool>(), c["allow"]!.GetValue<bool>()));
        foreach (var c in Cases["home"]!.AsArray()) Assert.Equal(c!["home"]!.GetValue<bool>(), LinkDiscovery.IsHomeAddress(IPAddress.Parse(c["address"]!.GetValue<string>())));
        foreach (var c in Cases["names"]!.AsArray()) Assert.Equal(c!["shown"]!.GetValue<string>(), LinkProtocol.CleanName(c["given"]!.GetValue<string>()));
    }

    sealed class Pair : IAsyncDisposable
    {
        public required X509Certificate2 PcKey, PhoneKey; public required LinkConnection AtPc, AtPhone; public List<Task> Loops = new();
        public string PcId => LinkIdentity.IdOf(PcKey); public string PhoneId => LinkIdentity.IdOf(PhoneKey);
        public void Run() { Loops.Add(AtPc.RunAsync()); Loops.Add(AtPhone.RunAsync()); }
        public async ValueTask DisposeAsync() { await AtPhone.DisposeAsync(); await AtPc.DisposeAsync(); await Task.WhenAll(Loops); }
    }

    static async Task<Pair> ConnectAsync(string? expected = null)
    {
        var pc = LinkIdentity.Load(LinkIdentity.Create()); var phone = LinkIdentity.Load(LinkIdentity.Create()); var door = new TcpListener(IPAddress.Loopback, 0); door.Start();
        try
        {
            var answer = Task.Run(async () => await LinkConnection.AnswerAsync(await door.AcceptTcpClientAsync(Soon), pc, Pc, Soon));
            var call = LinkConnection.CallAsync((IPEndPoint)door.LocalEndpoint, phone, Phone, expected ?? LinkIdentity.IdOf(pc), Soon);
            try { var atPhone = await call; return new Pair { PcKey = pc, PhoneKey = phone, AtPc = await answer, AtPhone = atPhone }; } catch { try { await answer; } catch (Exception) { } throw; }
        }
        finally { door.Stop(); }
    }

    [Fact]
    public async Task Both_sides_know_the_key_and_the_name_of_the_other()
    {
        await using var p = await ConnectAsync();
        Assert.Equal(p.PhoneId, p.AtPc.PeerId); Assert.Equal(p.PcId, p.AtPhone.PeerId); Assert.Equal("Pixel", p.AtPc.Peer.Name); Assert.Equal("windows", p.AtPhone.Peer.Kind); p.Run();
    }

    [Fact]
    public async Task A_device_with_another_key_is_not_talked_to() => await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(new string('a', 64)));

    [Fact]
    public async Task Both_ask_over_one_connection_and_a_refusal_keeps_its_code()
    {
        await using var p = await ConnectAsync();
        p.AtPc.OnRequest = (m, a) => m == "server.select" ? Task.FromResult<JsonNode?>(new JsonObject { ["now"] = a.Text("id") }) : throw new LinkRefusedException("denied");
        p.AtPhone.OnRequest = async (m, _) => { await Task.Delay(300); return "phone:" + m; };
        var heard = new TaskCompletionSource<string>(); p.AtPhone.OnEvent = (m, a) => heard.TrySetResult(m + a.Text("vpn")); p.Run();
        var slow = p.AtPc.AskAsync("state.get"); var quick = await p.AtPhone.AskAsync("server.select", new JsonObject { ["id"] = "kz-1" });
        Assert.Equal("kz-1", quick!["now"]!.GetValue<string>()); Assert.False(slow.IsCompleted); Assert.Equal("phone:state.get", (await slow)!.GetValue<string>());
        Assert.Equal("denied", (await Assert.ThrowsAsync<LinkRefusedException>(() => p.AtPhone.AskAsync("vpn.off"))).Code);
        await p.AtPc.TellAsync("state", new JsonObject { ["vpn"] = "on" }); Assert.Equal("stateon", await heard.Task.WaitAsync(Soon));
        var big = string.Concat(Enumerable.Repeat("сервер ", 60_000)); p.AtPhone.OnRequest = (_, _) => Task.FromResult<JsonNode?>(big); Assert.Equal(big, (await p.AtPc.AskAsync("servers.list"))!.GetValue<string>());
        p.AtPhone.OnRequest = (_, _) => Task.FromResult<JsonNode?>(big + big); Assert.Equal("failed", (await Assert.ThrowsAsync<LinkRefusedException>(() => p.AtPc.AskAsync("servers.list"))).Code);
    }

    [Fact]
    public async Task A_question_ends_at_once_when_the_device_goes()
    {
        await using var p = await ConnectAsync(); p.AtPc.OnRequest = async (_, _) => { await Task.Delay(Timeout.Infinite, Soon); return null; }; p.Run();
        var ask = p.AtPhone.AskAsync("state.get"); await Task.Delay(200); await p.AtPc.DisposeAsync(); await Assert.ThrowsAsync<IOException>(() => ask.WaitAsync(TimeSpan.FromSeconds(60)));
    }

    /// Two pairing machines joined by the real connection.
    static (LinkPairing Pc, LinkPairing Phone) Machines(Pair p, Func<string, bool>? takeQr = null)
    {
        var pc = new LinkPairing(false, p.PcId, p.PhoneId, takeQr); var phone = new LinkPairing(true, p.PhoneId, p.PcId);
        p.AtPc.OnPairing = m => { if (pc.Handle(m) is { } a) _ = p.AtPc.SendAsync(a); }; p.AtPhone.OnPairing = m => { if (phone.Handle(m) is { } a) _ = p.AtPhone.SendAsync(a); }; return (pc, phone);
    }
    static async Task Until(Func<bool> done) { for (var c = System.Diagnostics.Stopwatch.StartNew(); c.Elapsed < TimeSpan.FromSeconds(60) && !done();) await Task.Delay(10); Assert.True(done()); }

    [Fact]
    public async Task Paired_only_after_the_person_said_yes_on_both()
    {
        await using var p = await ConnectAsync(); var (pc, phone) = Machines(p); p.Run(); await p.AtPhone.SendAsync(phone.Start());
        await Until(() => pc.Status == PairingStatus.Compare && phone.Status == PairingStatus.Compare); Assert.Equal(pc.Digits, phone.Digits); Assert.Matches(@"^\d{3} \d{3}$", pc.Digits);
        await p.AtPhone.SendAsync(phone.Confirm()!); await Task.Delay(200); Assert.Equal(PairingStatus.Compare, pc.Status); Assert.Equal(PairingStatus.Compare, phone.Status);
        await p.AtPc.SendAsync(pc.Confirm()!); await Until(() => pc.Status == PairingStatus.Paired && phone.Status == PairingStatus.Paired);
    }

    [Fact]
    public async Task A_no_on_one_device_ends_it_on_the_other()
    {
        await using var p = await ConnectAsync(); var (pc, phone) = Machines(p); p.Run(); await p.AtPhone.SendAsync(phone.Start()); await Until(() => pc.Status == PairingStatus.Compare);
        await p.AtPc.SendAsync(pc.Reject()!); await Until(() => phone.Status == PairingStatus.Failed); Assert.Null(phone.Confirm());
    }

    /// The device in the middle has its own key, so it talks to each side as somebody else: the digits differ and the person sees it. With the number sent before the hash it is caught by the machine itself.
    [Fact]
    public void A_device_in_the_middle_gives_other_digits_and_cannot_change_its_number()
    {
        string pcId = new('1', 64), phoneId = new('2', 64), middle = new('3', 64); var phone = new LinkPairing(true, phoneId, middle); var pc = new LinkPairing(false, pcId, middle);
        var toPhone = new LinkPairing(false, middle, phoneId); var toPc = new LinkPairing(true, middle, pcId);
        toPhone.Handle(phone.Handle(toPhone.Handle(phone.Start())!)!); pc.Handle(toPc.Handle(pc.Handle(toPc.Start())!)!);
        Assert.Equal(PairingStatus.Compare, phone.Status); Assert.Equal(PairingStatus.Compare, pc.Status); Assert.NotEqual(phone.Digits, pc.Digits);
        var honest = new LinkPairing(false, pcId, middle); honest.Handle(new JsonObject { ["t"] = "pair.start", ["commit"] = LinkCode.Commit(LinkCode.NewNonce()) });
        var no = honest.Handle(new JsonObject { ["t"] = "pair.reveal", ["nonce"] = LinkCode.NewNonce() }); Assert.Equal("pair.no", no!.Text("t")); Assert.Equal(PairingStatus.Failed, honest.Status);
        var early = new LinkPairing(false, pcId, middle); early.Handle(new JsonObject { ["t"] = "pair.yes" }); Assert.Equal(PairingStatus.Failed, early.Status);
    }

    [Fact]
    public async Task The_qr_code_pairs_at_once_and_only_once()
    {
        var now = DateTimeOffset.UtcNow; var shown = new QrSecret(() => now); var secret = shown.New();
        await using (var p = await ConnectAsync()) { var (pc, phone) = Machines(p, proof => shown.Take(proof, p.PhoneId, p.PcId)); p.Run(); await p.AtPhone.SendAsync(phone.Start(secret)); await Until(() => pc.Status == PairingStatus.Paired && phone.Status == PairingStatus.Paired); }
        await using (var p = await ConnectAsync()) { var (pc, phone) = Machines(p, proof => shown.Take(proof, p.PhoneId, p.PcId)); p.Run(); await p.AtPhone.SendAsync(phone.Start(secret)); await Until(() => phone.Status == PairingStatus.Failed); Assert.Equal(PairingStatus.Failed, pc.Status); }
        var old = shown.New(); now += QrSecret.Life; Assert.False(shown.Take(LinkCode.QrProof(old, "a", "b"), "a", "b"));
    }

    /// The networks of the owner's PC as Windows named them on 2026-12-22 (Hyper-V, VirtualBox, VMware, Tailscale; the Wi-Fi was free).
    [Fact]
    public void The_hotspot_shares_the_network_with_the_way_out()
    {
        var pc = new Kvn.Services.Sharing.UplinkCandidate[] { new("Ethernet", 6, false, false), new("vEthernet (External)", 6, true, true) };
        Assert.Equal("vEthernet (External)", Kvn.Services.Sharing.HotspotUplink.Pick(pc)!.Adapter);
        var tun = new Kvn.Services.Sharing.UplinkCandidate[] { new("xftun0", 53, true, true), new("Ethernet", 6, false, false), new("vEthernet (External)", 6, true, false) };
        Assert.Equal("vEthernet (External)", Kvn.Services.Sharing.HotspotUplink.Pick(tun)!.Adapter);
        Assert.Null(Kvn.Services.Sharing.HotspotUplink.Pick(tun[..1]));
    }

    [Fact]
    public void Strangers_are_shut_out_after_five_failures_for_ten_minutes()
    {
        var now = DateTimeOffset.UtcNow; var gate = new PairingGate(() => now); Assert.True(gate.TryEnter()); Assert.False(gate.TryEnter()); gate.Leave(true);
        for (int i = 0; i < PairingGate.MaxFailures; i++) { Assert.True(gate.TryEnter()); gate.Leave(false); } Assert.False(gate.TryEnter()); now += PairingGate.Window; Assert.True(gate.TryEnter());
    }

    [Fact]
    public async Task A_device_is_found_and_a_stranger_gets_no_name()
    {
        string pc = new('1', 64), phone = new('2', 64); bool visible = false, paired = false;
        using var responder = new LinkResponder((packet, from) => LinkDiscovery.Reply(packet, from, pc, "Компьютер", "windows", 47814, visible, id => paired && id == phone), IPAddress.Loopback, 0);
        async Task<IReadOnlyList<LinkFound>> Find(string id) => await LinkDiscovery.FindAsync(id, new[] { IPAddress.Loopback }, TimeSpan.FromMilliseconds(400), new IPEndPoint(IPAddress.Loopback, responder.Port), Soon);
        Assert.Empty(await Find(phone)); paired = true; var found = Assert.Single(await Find(phone)); Assert.Equal(("Компьютер", 47814, pc), (found.Name, found.Port, found.Id));
        paired = false; visible = true; Assert.Single(await Find(new string('4', 64))); Assert.Empty(await Find(pc));
        Assert.Null(LinkDiscovery.Reply(LinkDiscovery.Who(phone), IPAddress.Parse("8.8.8.8"), pc, "x", "windows", 47814, true, _ => true));
    }
}
