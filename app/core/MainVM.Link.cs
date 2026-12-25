using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Kvn.Link;
using Kvn.Services;
using Kvn.Services.Sharing;
namespace Kvn.Core;

/// What the protected file `devices.dat` holds: the key of this PC and the paired devices.
public sealed class LinkState_ { public string Key { get; set; } = ""; public List<LinkPeer> Peers { get; set; } = new(); }

/// The PC as a paired phone sees and commands it (owner 2026-12-22, docs/design/device-link.md). The channel is `Kvn.Link`; here are the commands. Every command runs on the window's thread, as a click does, and answers at once: how it ends the phone
/// hears as news of the state. No answer carries an address, a link or a key of a server.
public sealed partial class MainVM
{
    /// The «Устройства» page.
    public DevicesVM Devices { get; private set; } = null!;
    LinkHub? _hub; string _toldState = "";
    /// The channel itself, for the tests and the picture run; null until the page was opened or a device is paired.
    public LinkHub? DeviceHub => _hub;

    void WireDevices()
    {
        var store = new StateStore(Path.Combine(_paths.DataDirectory, "devices.dat")); var kept = _persist ? store.Load<LinkState_>() : new LinkState_(); var gate = new object();
        _announceTimer = new Timer(_ => AnnounceSoon(), null, Timeout.Infinite, Timeout.Infinite);
        LinkHub Open()
        {
            if (kept.Key.Length == 0) { kept.Key = Convert.ToBase64String(LinkIdentity.Create()); if (_persist) store.Save(kept); }
            var hub = new LinkHub(new LinkHost(LinkIdentity.Load(Convert.FromBase64String(kept.Key)), () => Environment.MachineName, "windows " + Version, () => { lock (gate) return kept.Peers.ToList(); },
                peers => { lock (gate) { kept.Peers = peers.ToList(); if (_persist) store.Save(kept); } }, () => Cfg.AllowControl, OnDeviceCommand, DeviceAddresses, t => _post(() => Log("INFO", "devices", t))));
            hub.Start(_persist ? null : IPAddress.Loopback, _persist ? LinkProtocol.Port : 0, _persist ? LinkProtocol.DiscoveryPort : 0); _hub = hub;
            if (_persist) _ = Task.Run(async () =>
            {
                var error = LanFirewall.Apply(true, new[] { Environment.ProcessPath! }, true, "ZapretKVN Next devices", hub.Port, LinkProtocol.DiscoveryPort); _post(() => Log(error.Length == 0 ? "INFO" : "ERROR", "devices", error.Length == 0 ? $"Связь с устройствами дома: порт {hub.Port}" : "Правило брандмауэра для устройств: " + error));
                await hub.AnnounceAsync();
            });
            return hub;
        }
        // nothing listens on this PC until the person opens the page for the first time; the key made then says so at the next start
        Devices = new DevicesVM(Cfg, Share, Open, kept.Peers.Count > 0, t => ShowToast(t), _post); Devices.Forgotten += ForgetLogin; Share.HotspotChanged += () => { TellState(); if (Share.HotspotNow.On) AnnounceSoon(); };
        Cfg.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Settings.AllowControl) or nameof(Settings.ShareVpn) or nameof(Settings.Tun)) TellState(); };
        if (_persist) { NetworkChange.NetworkAddressChanged += (_, _) => _announceTimer!.Change(3000, Timeout.Infinite); if (kept.Key.Length > 0) _ = Task.Run(Devices.EnsureOpen); }
    }
    /// Off the window's thread: it reads the adapters of Windows, and right after the access point came up that alone held the window for 3.3 s (the owner's PC, 2026-12-24).
    Timer? _announceTimer; void AnnounceSoon() { if (_hub is { } hub) _ = Task.Run(hub.AnnounceAsync); }

    /// The home addresses of this PC, its own hotspot too: that adapter has no gateway, so the QR code of a phone never needs it, but a phone on the hotspot does.
    IReadOnlyList<IPAddress> DeviceAddresses()
    {
        if (!_persist) return new[] { IPAddress.Parse("192.168.1.2") };
        var home = LanFirewall.LanAddresses(_conn.TunInterface).Select(IPAddress.Parse);
        var hotspot = Kvn.Cores.NetworkAdapters.All().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.Description.Contains("Virtual Adapter", StringComparison.OrdinalIgnoreCase))
            .SelectMany(n => Kvn.Cores.NetworkAdapters.Properties(n)?.UnicastAddresses.Select(a => a.Address) ?? Array.Empty<IPAddress>()).Where(a => a.AddressFamily == AddressFamily.InterNetwork && LinkDiscovery.IsHomeAddress(a));
        return home.Concat(hotspot).Distinct().ToList();
    }

    Task<T> OnWindow<T>(Func<T> work) { var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously); _post(() => { try { done.SetResult(work()); } catch (Exception e) { done.SetException(e); } }); return done.Task; }

    async Task<JsonNode?> OnDeviceCommand(LinkPeer peer, string method, JsonObject args)
    {
        if (!LinkRights.Reading.Contains(method)) _post(() => Log("INFO", "devices", $"{peer.Name}: {method}"));
        switch (method)
        {
            case "state.get" or "state.watch": return await OnWindow(StateForDevices);
            case "servers.list": return await OnWindow(ServersForDevices);
            case "vpn.on" or "server.select":
                return await OnWindow<JsonNode?>(() =>
                {
                    var id = args.Text("server"); var row = id is null ? null : All.FirstOrDefault(s => s.StoredId == id); if (id is not null && row is null) throw new LinkRefusedException("no-server"); if (All.Count == 0) throw new LinkRefusedException("no-server");
                    // choosing a server while the VPN is off only chooses it, as on the phone itself
                    if (method == "server.select" && _conn.State == LinkState.Off) { _lib.Select(row?.StoredId ?? throw new LinkRefusedException("no-server")); CurrentServer = row; TellState(); }
                    else { if (row is not null) _ = GuardedCommand(() => ConnectToAsync(row)); else if (_conn.State == LinkState.Off) _ = GuardedCommand(() => Connect()); ShowToast($"{peer.Name}: " + (row is null ? "подключаю VPN" : $"подключаю «{row.Name}»")); }
                    return StateForDevices();
                });
            case "vpn.off": return await OnWindow<JsonNode?>(() => { if (_conn.State != LinkState.Off || _waitingNet) { ShowToast($"{peer.Name}: VPN выключен"); _ = GuardedCommand(Disconnect); } return StateForDevices(); });
            case "ping.start":
                return await OnWindow<JsonNode?>(() =>
                {
                    if (_pinger.Busy) return new JsonObject { ["count"] = 0, ["busy"] = true };
                    var only = (args["servers"] as JsonArray)?.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : "").ToHashSet(); var due = _lib.State.Servers.Where(s => (only is null || only.Contains(s.Id)) && MayMeasure(s.Id, Kvn.Services.Measurements.MeasureKind.Ping)).ToList();
                    if (due.Count > 0) RequestPings(due, announceEach: false); return new JsonObject { ["count"] = due.Count };
                });
            case "share.set": return await OnWindow<JsonNode?>(() => { Share.On = args.Flag("on"); return StateForDevices(); });
            case "share.login": return await OnWindow<JsonNode?>(() => LoginForDevice(peer));
            case "hotspot.get": await Share.ReadHotspotAsync(); return await OnWindow<JsonNode?>(() => HotspotForDevices(true));
            case "hotspot.set":
                var error = await await OnWindow(() => Share.SetHotspotAsync(args.Flag("on"))); if (error.Length > 0) { _post(() => Log("WARN", "devices", error)); throw new LinkRefusedException("hotspot"); }
                return await OnWindow<JsonNode?>(() => HotspotForDevices(true));
            default: throw new LinkRefusedException("unknown");
        }
    }
    async Task GuardedCommand(Func<Task> run) { try { await run(); } catch (Exception e) when (e is not OutOfMemoryException) { Log("ERROR", "devices", e.Message); ShowToast("Ошибка: " + e.Message); } }

    static string VpnWord(ConnState s) => s switch { ConnState.On => "on", ConnState.Connecting => "connecting", ConnState.Stopping => "stopping", _ => "off" };

    JsonNode? StateForDevices()
    {
        var row = CurrentServer; var state = new JsonObject
        {
            ["vpn"] = VpnWord(_state), ["mode"] = Cfg.Tun ? "tun" : "proxy", ["control"] = Cfg.AllowControl, ["servers"] = All.Count, ["share"] = Share.On, ["hotspot"] = HotspotForDevices(false),
        };
        if (_state == ConnState.Off && _failure is { } broken && row is not null && broken.Line == row.Name) state["failed"] = true;
        if (row is not null) state["server"] = new JsonObject { ["id"] = row.StoredId, ["name"] = row.Name, ["country"] = row.Country, ["proto"] = row.Proto, ["ping"] = row.Ping is > 0 and < 9999 ? row.Ping : 0 };
        // the state says «on» a moment before the time of the connection is written down; an empty date east of Greenwich has no Unix time and threw here, inside the connecting (owner's PC, UTC+3, 2026-12-22)
        if (_state == ConnState.On && _since != default) state["since"] = new DateTimeOffset(_since).ToUnixTimeSeconds(); return state;
    }

    JsonObject HotspotForDevices(bool secrets)
    {
        var h = Share.HotspotNow; var o = new JsonObject { ["possible"] = h.Possible, ["on"] = h.On, ["vpn"] = h.On && _state == ConnState.On && Cfg.Tun }; if (secrets && h.On) { o["name"] = h.Name; o["password"] = h.Password; } return o;
    }

    JsonNode? ServersForDevices()
    {
        var sub = _lib.State.Servers.ToDictionary(s => s.Id, s => s.SubscriptionId); var names = Kvn.Services.Subscriptions.SubscriptionLabels.Unique(_lib.State.Subscriptions.Select(x => (x.Id, x.Name))); const int most = 5000;   // a frame holds about 6000 rows
        return new JsonObject
        {
            ["subs"] = new JsonArray(_lib.State.Subscriptions.Select(s => (JsonNode?)new JsonObject { ["id"] = s.Id, ["name"] = names.TryGetValue(s.Id, out var n) ? n : s.Name }).ToArray()), ["cut"] = All.Count > most,
            ["servers"] = new JsonArray(All.Where(s => s.StoredId.Length > 0).Take(most).Select(s => (JsonNode?)new JsonObject { ["id"] = s.StoredId, ["name"] = s.Name, ["country"] = s.Country, ["proto"] = s.Proto, ["sub"] = sub.GetValueOrDefault(s.StoredId, ""), ["ping"] = s.Ping, ["fav"] = s.Favorite }).ToArray()),
        };
    }

    /// «Выходить в интернет через этот компьютер»: the phone gets a login of its own on the phones' port, with the cap of the tariff. The phone asks every second until it is `ready`.
    JsonNode? LoginForDevice(LinkPeer peer)
    {
        var known = Cfg.SharedPhones.FirstOrDefault(p => p.Peer == peer.Id); var before = known ?? Cfg.SharedPhones.FirstOrDefault(p => p.Peer.Length == 0 && p.Name == peer.Name); var devices = _lib.State.PhoneShareDevices;
        if (before is null)
        {
            if (!PhoneShare.CanPair(Cfg.SharedPhones.Count, devices)) throw new LinkRefusedException("limit");
            EnsurePhoneSpare(); known = Cfg.PhoneSpare! with { Name = peer.Name, AddedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Peer = peer.Id };
            Cfg.SharedPhones = Cfg.SharedPhones.Append(known).ToList(); Cfg.PhoneSpare = PhoneShare.NewLogin("", DateTimeOffset.UtcNow); Log("INFO", "lan", $"Интернет через этот компьютер: «{known.Name}»"); RefreshPhones();
        }
        else if (known is null) { known = before with { Peer = peer.Id }; Cfg.SharedPhones = Cfg.SharedPhones.Select(p => p.User == before.User ? known : p).ToList(); RefreshPhones(); }
        if (!Share.On) Share.On = true; bool ready = _conn.State == LinkState.On && _conn.ActivePhoneUsers.Contains(known.User);
        // the running core was started without this login: it starts again, once for this phone (until 1.0.15 nobody did it, and the phone gave up after 25 seconds)
        if (!ready && _conn.State == LinkState.On && _loginRestart != known.User) { _loginRestart = known.User; ShowToast($"«{known.Name}» выходит в интернет через этот компьютер: перезапускаю VPN"); _ = GuardedCommand(ReconnectToSelected); }
        else if (ready) _loginRestart = "";
        return new JsonObject { ["user"] = known.User, ["password"] = known.Password, ["port"] = _conn.PhonesPort > 0 ? _conn.PhonesPort : Cfg.PhonesPort, ["name"] = "Компьютер " + Environment.MachineName, ["ready"] = ready };
    }
    string _loginRestart = "";
    void ForgetLogin(LinkPeer peer) { if (Cfg.SharedPhones.All(p => p.Peer != peer.Id)) return; Cfg.SharedPhones = Cfg.SharedPhones.Where(p => p.Peer != peer.Id).ToList(); RefreshPhones(); }

    /// News for the paired devices, only when something they show has changed.
    void TellState()
    {
        if (_hub is not { } hub) return; var state = (JsonObject)StateForDevices()!; var text = state.ToJsonString(); if (text == _toldState) return; _toldState = text; hub.Tell("state", state);
    }
    void TellTraffic() { if (_hub is { Watched: true } hub) hub.Tell("live", new JsonObject { ["down"] = Math.Round(_down, 4), ["up"] = Math.Round(_up, 4) }, live: true); }
    void CloseDevices() { _announceTimer?.Dispose(); if (_hub is { } hub) try { hub.DisposeAsync().AsTask().Wait(1000); } catch (AggregateException) { } }
    void TellPings(bool finished) { if (finished && _hub is { Watched: true } hub) hub.Tell("servers", new JsonObject(), live: true); }
}
