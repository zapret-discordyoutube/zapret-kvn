using System.Net;
using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Link;
namespace Spike;

/// The «Устройства» page in a picture run: a second `LinkHub` in this process plays the phone, paired over the real channel on the loopback address; the servers it shows are those of the picture data.
static class DeviceShots
{
    sealed class SampleHotspot(IHotspot? real) : IHotspot { public IHotspot? Real => real; bool _on; public Task<HotspotState> ReadAsync() => Task.FromResult(new HotspotState(true, "", _on, "Zapret-Home", "sample-12345", Array.Empty<string>())); public async Task<string> SwitchAsync(bool on) { await Task.Delay(1500); _on = on; return ""; } }

    public static async Task Take(MainVM vm, Action<string> open, Func<string, Task> save, Func<Task> toEnd)
    {
        var real = vm.Share.Hotspot; vm.Share.Hotspot = new SampleHotspot(real); open("devices"); for (int i = 0; i < 40 && vm.DeviceHub is null; i++) await Task.Delay(100); await Task.Delay(1200); vm.ClearToastsForRender(); await save("devices-empty");
        vm.Devices.InviteCmd.Execute(null); await Task.Delay(900); await save("devices-qr"); vm.Devices.HideInviteCmd.Execute(null);
        var peers = new List<LinkPeer>(); string current = vm.All.FirstOrDefault(s => s.StoredId.Length > 0)?.StoredId ?? "", vpn = "on";
        JsonObject State() { var row = vm.All.FirstOrDefault(s => s.StoredId == current); return new JsonObject { ["vpn"] = vpn, ["control"] = true, ["server"] = row is null ? null : new JsonObject { ["id"] = row.StoredId, ["name"] = row.Name, ["country"] = row.Country, ["proto"] = row.Proto } }; }
        var rows = vm.All.Where(s => s.StoredId.Length > 0).Select(s => new { s.StoredId, s.Name, s.Country, s.Proto, s.Ping, s.Favorite }).ToList();
        await using var phone = new LinkHub(new LinkHost(LinkIdentity.Load(LinkIdentity.Create()), () => "Pixel 8", "picture", () => peers.ToList(), p => { peers.Clear(); peers.AddRange(p); }, () => true, (_, method, args) =>
        {
            if (method == "server.select") current = args.Text("server") ?? current; else if (method == "vpn.off") vpn = "off";
            JsonNode? answer = method == "servers.list" ? new JsonObject { ["subs"] = new JsonArray(), ["servers"] = new JsonArray(rows.Select(s => (JsonNode?)new JsonObject { ["id"] = s.StoredId, ["name"] = s.Name, ["country"] = s.Country, ["proto"] = s.Proto, ["ping"] = s.Ping, ["fav"] = s.Favorite }).ToArray()) } : State();
            return Task.FromResult(answer);
        }, () => new[] { IPAddress.Loopback }, _ => { }, "android"));
        phone.Start(IPAddress.Loopback, 0, 0); LinkPairingSession? asked = null; phone.PairingStarted += s => asked = s; open("servers"); await Task.Delay(900);   // the digits stand over every page, not only over «Устройства»
        await phone.PairAsync(new LinkFound(vm.DeviceHub!.Id, "PC", "windows", IPAddress.Loopback, vm.DeviceHub.Port)); for (int i = 0; i < 50 && !vm.Devices.Comparing; i++) await Task.Delay(100); await Task.Delay(500); await save("devices-digits");
        vm.Devices.ConfirmCmd.Execute(null); await Task.Delay(300); await save("devices-digits-confirmed"); asked?.Confirm(); open("devices"); for (int i = 0; i < 50 && !vm.Devices.HasRemote; i++) await Task.Delay(100); await Task.Delay(1200); phone.Tell("live", new JsonObject { ["down"] = 42.5, ["up"] = 3.1 }, live: true); await Task.Delay(500); vm.ClearToastsForRender(); await Task.Delay(400); await save("devices-control");
        var tun = vm.Cfg.Tun;
        vm.Share.Kind = "wifi"; foreach (var inTun in new[] { true, false }) { vm.Cfg.Tun = inTun; await Task.Delay(700); vm.ClearToastsForRender(); await toEnd(); await save(inTun ? "devices-wifi-off" : "devices-wifi-proxy"); }
        vm.Cfg.Tun = true; vm.Share.HotspotCmd.Execute(null); await Task.Delay(500); vm.ClearToastsForRender(); await toEnd(); await save("devices-wifi-busy"); await Task.Delay(2500); await toEnd(); await save("devices-wifi-on"); vm.Share.HotspotCmd.Execute(null); await Task.Delay(2500); vm.Cfg.Tun = tun; vm.Share.Kind = "phone";
        foreach (var row in vm.Devices.Peers.ToList()) row.Forget.Execute(null); vm.Share.Hotspot = real; await vm.Share.ReadHotspotAsync(); vm.ClearToastsForRender();
    }
}
