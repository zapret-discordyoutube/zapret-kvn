using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Kvn.Link;
using Xunit;
namespace Kvn.Tests;

/// The PC side for the Kotlin tests of the Android app (`device-link`, LinkInteropTest): it answers real calls for a while. Runs only when the file to write its address to is named.
public class DeviceLinkHostTests
{
    [Fact]
    public async Task Answer_the_phone()
    {
        if (Environment.GetEnvironmentVariable("KVN_LINK_HOST_FILE") is not { Length: > 0 } file) return;
        var key = LinkIdentity.Load(LinkIdentity.Create()); var id = LinkIdentity.IdOf(key); var secret = new QrSecret(); var door = new TcpListener(IPAddress.Loopback, 0); door.Start(); int port = ((IPEndPoint)door.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(int.Parse(Environment.GetEnvironmentVariable("KVN_LINK_HOST_SECONDS") ?? "120"))); int calls = 0;
        using var responder = new LinkResponder((p, from) => LinkDiscovery.Reply(p, from, id, "Компьютер", "windows", port, true, _ => false), IPAddress.Loopback, 0);
        // the whole hub of the program too (LinkPhoneTest): it confirms every pairing by digits, forgets on demand and tells what it was asked
        string picked = "s0"; int live = 0; bool hotspot = false, share = false; var names = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "corpus", "server-naming.golden.json")))!["cases"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()).Where(n => n.Trim().Length > 0).Distinct().Take(40).ToList();
        var peers = new List<LinkPeer>(); LinkHub hub = null!; hub = new LinkHub(new LinkHost(LinkIdentity.Load(LinkIdentity.Create()), () => "Мой ПК", "test", () => peers.ToList(), p => peers = p.ToList(), () => true, async (peer, method, args) =>
        {
            // the test on a device drives the PC by it: a command the PC gives the phone, a new invite, how many speeds the phone has told
            if (method == "share.login") return args.Flag("invite") ? new JsonObject { ["invite"] = hub.NewInvite() } : args.Flag("live") ? new JsonObject { ["live"] = Volatile.Read(ref live) } : await hub.AskAsync(peer.Id, args.Text("ask")!, args["args"]?.DeepClone() as JsonObject);
            if (method == "vpn.off") { hub.Tell("state", new JsonObject { ["vpn"] = "off" }); return null; }
            if (method == "vpn.on") return await hub.AskAsync(peer.Id, "server.select", new JsonObject { ["server"] = "s1" });
            // «ask»: what the phone itself answers to the PC, for the test on a device
            if (method == "ping.start") return new JsonObject { ["phone"] = await hub.AskAsync(peer.Id, "state.get"), ["servers"] = await hub.AskAsync(peer.Id, "servers.list") };
            if (method == "server.select") picked = args.Text("server") ?? picked; if (method == "hotspot.set") hotspot = args.Flag("on"); if (method == "share.set") share = args.Flag("on");
            var spot = new JsonObject { ["possible"] = true, ["on"] = hotspot, ["vpn"] = hotspot }; if (method.StartsWith("hotspot.") && hotspot) { spot["name"] = "Zapret-Home"; spot["password"] = "sample-12345"; } if (method.StartsWith("hotspot.")) return spot;
            if (method == "servers.list") return new JsonObject { ["subs"] = new JsonArray(), ["servers"] = new JsonArray(names.Select((n, i) => (JsonNode?)new JsonObject { ["id"] = "s" + i, ["name"] = n, ["country"] = "", ["proto"] = "VLESS", ["ping"] = 0 }).ToArray()) };
            return new JsonObject { ["vpn"] = "on", ["peer"] = peer.Name, ["control"] = true, ["share"] = share, ["hotspot"] = spot, ["server"] = new JsonObject { ["id"] = picked, ["name"] = names[int.Parse(picked[1..])] } };
        }, () => new[] { IPAddress.Loopback }, _ => { })) { Visible = true };
        hub.PairingStarted += s => s.Changed += () => { if (s.Status == PairingStatus.Compare && !s.Confirmed) s.Confirm(); }; hub.News += (_, what, _) => { if (what == "live") Interlocked.Increment(ref live); }; hub.Start(IPAddress.Loopback, 0, 0);
        // what the PC sees of the phone, every three seconds: whether it can be reached while its app is not on the screen
        if (Environment.GetEnvironmentVariable("KVN_LINK_HOST_LOG") is { Length: > 0 } log) _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                string line = "нет связи"; if (peers.FirstOrDefault(p => hub.IsOnline(p.Id)) is { } p) try { line = "на связи, VPN " + (await hub.AskAsync(p.Id, "state.get") as JsonObject)?.Text("vpn"); } catch (Exception e) when (e is IOException or OperationCanceledException or LinkRefusedException) { line = "не отвечает"; }
                await File.AppendAllTextAsync(log, $"{DateTime.Now:HH:mm:ss} {line}\n"); await Task.Delay(3000);
            }
        });
        await File.WriteAllTextAsync(file + ".part", $"{port} {id} {secret.New()} {responder.Port} {hub.Port} {hub.Id} {hub.SearchPort} {hub.NewInvite()}"); File.Move(file + ".part", file, true);
        try
        {
            while (true)
            {
                var tcp = await door.AcceptTcpClientAsync(stop.Token); LinkConnection c; try { c = await LinkConnection.AnswerAsync(tcp, key, new LinkHello("Компьютер", "windows", "test"), stop.Token); } catch (Exception e) when (e is not OperationCanceledException) { continue; }
                calls++; var pairing = new LinkPairing(false, id, c.PeerId, proof => secret.Take(proof, c.PeerId, id));
                c.OnPairing = m => { bool shown = pairing.Digits.Length > 0; if (pairing.Handle(m) is { } a) _ = c.SendAsync(a); if (!shown && pairing.Digits.Length > 0) { _ = c.TellAsync("digits", new JsonObject { ["d"] = pairing.Digits }); _ = c.SendAsync(pairing.Confirm()!); } };
                c.OnRequest = async (m, a) =>
                {
                    if (LinkRights.Refusal(m, pairing.Status == PairingStatus.Paired, true) is { } no) throw new LinkRefusedException(no);
                    if (m == "servers.list") return new JsonArray(Enumerable.Range(0, 2000).Select(i => (JsonNode?)new JsonObject { ["id"] = "s" + i, ["name"] = "Сервер " + i }).ToArray());
                    return new JsonObject { ["phone"] = await c.AskAsync("state.get", a.DeepClone() as JsonObject) };
                };
                _ = c.RunAsync();
            }
        }
        catch (OperationCanceledException) { }
        finally { door.Stop(); await hub.DisposeAsync(); }
        Assert.True(calls > 0, "никто не позвонил");
    }
}
