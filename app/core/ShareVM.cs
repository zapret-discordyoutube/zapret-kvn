using Kvn.Services;
using Kvn.Services.Sharing;
namespace Kvn.Core;

/// The Wi-Fi hotspot of this PC as the page needs it; the window project implements it (WinRT), a test or a picture run gives its own.
public interface IHotspot
{
    Task<HotspotState> ReadAsync();
    /// Turn it on or off; empty = done, else the reason in words.
    Task<string> SwitchAsync(bool on);
    /// The adapter of the running access point, null = it is off. It has no internet of its own: `HotspotRoute` gives it one.
    Guid? Served => null;
    /// Windows ended the access point by itself, or a device came or went.
    Action? Changed { set { } }
    /// What happens to a device that tries to join, for the journal: without a name or an address.
    Action<string>? Said { set { } }
    /// A device knew the network and did not get in: too far away or a wrong password.
    Action? Refused { set { } }
}
/// `Why`: why there is no hotspot on this PC (no Wi-Fi adapter, forbidden by the system), empty = possible. `Clients`: the devices on it now.
public sealed record HotspotState(bool Possible, string Why, bool On, string Name, string Password, IReadOnlyList<string> Clients)
{ public static readonly HotspotState None = new(false, "У этого компьютера нет Wi-Fi", false, "", "", Array.Empty<string>()); }

public sealed record ShareStep(int Number, string Text);
/// One thing to type on the other device, with its copy button.
public sealed record ShareField(string Label, string Value, Cmd Copy);
public sealed record ShareDeviceRow(string Name, string Detail, string State, bool Live);

/// Connecting a device on the page «Устройства» (owner 2026-12-21; one page with the paired devices since 2026-12-24): the person picks what they want to connect, gets the steps for exactly that device and what to type, and sees the device appear when it works.
/// The rules are in `ShareGuide`, `LanDevices` and `PhoneShare`; this class keeps the settings, the running core and the page in step.
public sealed class ShareVM : Obs
{
    readonly Settings _cfg; readonly ConnectionService _conn; readonly Action<string> _toast; readonly Action<string, string> _log; readonly Action<string> _copy; readonly Action<Action> _post; readonly Action _reconnect;
    HotspotState _hotspot = HotspotState.None; bool _busy, _active; IReadOnlyList<string> _addresses = Array.Empty<string>(); string _deviceKey = "";

    public ShareVM(Settings cfg, ConnectionService conn, Action<string> toast, Action<string, string> log, Action<string> copy, Action<Action> post, Action reconnect)
    {
        _cfg = cfg; _conn = conn; _toast = toast; _log = log; _copy = copy; _post = post; _reconnect = reconnect;
        conn.DeviceLogin = () => On && cfg.DeviceLogin is { } l ? (l.User, l.Password) : null; conn.RequestedDevicesPort = cfg.DevicesPort;
        cfg.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Settings.ShareVpn) or nameof(Settings.LanProxy) or nameof(Settings.Tun) or nameof(Settings.ProxyAuthEnabled) or nameof(Settings.SystemProxy)) Refresh(); if (e.PropertyName == nameof(Settings.TvDns)) _ = ApplyDoorAsync(); };
    }

    IHotspot? _spot;
    public IHotspot? Hotspot { get => _spot; set { _spot = value; if (value is not null) { value.Said = t => _post(() => _log("INFO", "Точка доступа Wi-Fi: " + t)); value.Refused = () => _post(OnRefused); } if (value is not null) value.Changed = () => { if (value.Served is null) try { Release(); } catch (Exception e) when (e is not OutOfMemoryException) { } _ = ReadHotspotAsync(); }; } }

    /// A try that failed is said until a device gets in or the access point is switched: a person who carries the phone closer reads it, and nothing has to count the time.
    bool _refused; void OnRefused() { _log("INFO", "Точка доступа Wi-Fi: устройство не смогло войти, связь слабая или пароль не тот"); if (_refused) return; _refused = true; RaiseHotspot(); }

    // ---- where the hotspot leads its devices ----
    HotspotRoute? _route; readonly SemaphoreSlim _routing = new(1, 1); int _routeAsked;
    /// The window project gives the real one. The network of the PC changes (another card, Wi-Fi instead of a cable): the way out follows it.
    public HotspotRoute? Route
    {
        get => _route;
        set { if (_route is null && value is not null) System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => { if (TunNow is not null || Hotspot?.Served is not null) _ = RouteHotspotAsync(TimeSpan.FromSeconds(1.5)); }; _route = value; _conn.BeforeTunChanges = value is null ? null : () => Task.Run(value.LetGo); _conn.TunIsShared = value is null ? null : () => value.Leads; if (value is not null && _cfg.HotspotShared) _ = Task.Run(() => { try { value.CleanUp(); _post(() => { _cfg.HotspotShared = false; _log("INFO", "Точка доступа Wi-Fi: прошлый запуск закрылся без неё, общий доступ Windows возвращён как было"); }); } catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _log("WARN", "Точка доступа Wi-Fi: " + e.Message)); } }); }
    }
    void Release() { _route?.Release(); _post(() => _cfg.HotspotShared = false); }
    string? TunNow => _conn.State == LinkState.On && _conn.Mode == TunnelMode.Tun ? _conn.TunInterface : null;
    bool _warnedOfWindows;

    /// Lead the devices of the access point into the TUN of this connection, or to the network card when the VPN is off or runs in the proxy mode. Several events in a row become one pass.
    /// Windows refuses: the access point is turned off, a network without internet helps nobody.
    public async Task RouteHotspotAsync(TimeSpan delay = default)
    {
        if (_route is not { } route || Hotspot is not { } hotspot) return; int asked = Interlocked.Increment(ref _routeAsked);
        if (delay > TimeSpan.Zero) { await Task.Delay(delay).ConfigureAwait(false); if (asked != _routeAsked) return; }
        await _routing.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_leaving) return; if (_conn.State is LinkState.Connecting or LinkState.Stopping) return;   // the way out stays as it is until the connection stands or is over; connected in the proxy mode counts as «no TUN»
            var tun = TunNow; WarnOfWindows(tun is not null && await Task.Run(() => route.WindowsServes(hotspot.Served)).ConfigureAwait(false)); if (hotspot.Served is not { } served) return;
            _post(() => _cfg.HotspotShared = true); var result = await Task.Run(() => route.Apply(served, tun)).ConfigureAwait(false);
            if (result == HotspotRouteResult.ToTun) _post(() => _log("INFO", "Точка доступа Wi-Fi: устройства выходят через VPN (TUN)")); else if (result == HotspotRouteResult.ToCard) _post(() => _log("INFO", "Точка доступа Wi-Fi: TUN не работает, устройства выходят через обычную сеть"));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_leaving || hotspot.Served is null) { _post(() => _log("INFO", $"Точка доступа Wi-Fi: сеть уже выключена, раздавать нечего (0x{e.HResult:X8})")); return; }
            _post(() => _log("ERROR", $"Точка доступа Wi-Fi: Windows не дала раздать интернет: {e.Message} (0x{e.HResult:X8})"));
            try { Release(); } catch (Exception) { } await hotspot.SwitchAsync(false).ConfigureAwait(false);
            _post(() => _toast(NoSharing)); await ReadHotspotAsync().ConfigureAwait(false);
        }
        finally { _routing.Release(); }
    }
    /// Switching off changes the network, and Windows reports it at once: a pass started by that report looked for the adapter that had just gone and wrote an ERROR (owner's PC, 2026-12-24). While the access point leaves, no pass begins, and a running one ends first.
    volatile bool _leaving;
    async Task LetGoAsync() { _leaving = true; await _routing.WaitAsync().ConfigureAwait(false); try { await Task.Run(Release).ConfigureAwait(false); } finally { _routing.Release(); } }
    const string NoSharing = "Точка доступа выключена: Windows не дала раздать через неё интернет";
    /// The hotspot of Windows takes the network card, and beside the TUN that stops the VPN of this PC itself. It is the person's own switch: the app says so once and does not touch it.
    void WarnOfWindows(bool on) { if (on && !_warnedOfWindows) _post(() => { _log("WARN", "Включён «Мобильный хот-спот» Windows: с ним VPN в режиме TUN не работает"); _toast("Выключите «Мобильный хот-спот» в параметрах Windows: с ним VPN не работает. Раздать сеть можно на странице «Устройства»"); }); _warnedOfWindows = on; }

    /// The VPN is off. A restart of the connection is off for a moment too: the way out goes to the card only when it stays off and nothing is waiting to connect.
    public async Task OnDisconnectedAsync(Func<bool> waiting) { if (Hotspot?.Served is null) return; await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false); if (_conn.State == LinkState.Off && !waiting()) await RouteHotspotAsync().ConfigureAwait(false); }

    /// The program ends, and its access point with it: nothing may keep pointing at adapters that are going away.
    /// True = there was one, and the settings have to be written once more.
    public bool OnExit() { if (Hotspot?.Served is null) return false; _leaving = true; try { _route?.Release(); _cfg.HotspotShared = false; Hotspot.SwitchAsync(false).Wait(TimeSpan.FromSeconds(4)); } catch (Exception e) when (e is not OutOfMemoryException) { _log("WARN", "Точка доступа Wi-Fi: " + e.Message); } return true; }

    /// Sharing with a password is on. Settings of an older version have no word about it: whoever opened the local proxy to the network then goes on sharing.
    public bool On
    {
        get => _cfg.ShareVpn ?? _cfg.LanProxy;
        set
        {
            if (value == On && _cfg.ShareVpn is not null) return;
            if (value) EnsureLogin(); _cfg.ShareVpn = value; if (!value && _cfg.LanProxy) _cfg.LanProxy = false;   // «off» closes every door, the one without a password too
            _log("INFO", value ? "Раздача VPN устройствам сети включена" : "Раздача VPN устройствам сети выключена"); Refresh();
        }
    }
    // ---- the way in for a TV that has only a DNS field ----
    TvDoor? _door; string _doorError = ""; readonly SemaphoreSlim _dooring = new(1, 1); bool _doorWatches;
    /// Picture and test runs never open ports: the running program says so once at its start.
    public bool DoorAllowed { get; set; }
    public string DoorButton => _cfg.TvDns ? "Выключить вход для телевизора" : "Включить вход для телевизора"; public Cmd DoorCmd => new(() => _cfg.TvDns = !_cfg.TvDns);

    /// Opens, moves (the address of the PC changed) or closes the door, as the setting says. Off the window thread: the firewall is slow.
    public async Task ApplyDoorAsync(TimeSpan delay = default)
    {
        if (!DoorAllowed) { _post(Refresh); return; }
        if (!_doorWatches) { _doorWatches = true; System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => { if (_cfg.TvDns) _ = ApplyDoorAsync(TimeSpan.FromSeconds(2)); }; }
        if (delay > TimeSpan.Zero) await Task.Delay(delay).ConfigureAwait(false);
        await _dooring.WaitAsync().ConfigureAwait(false);
        try
        {
            bool on = _cfg.TvDns; var addresses = await Task.Run(() => LanFirewall.LanAddresses(_conn.TunInterface)).ConfigureAwait(false); var address = addresses.FirstOrDefault() ?? "";
            if (on && _door?.Address?.ToString() == address) return; if (_door is { } old) { _door = null; await old.DisposeAsync().ConfigureAwait(false); }
            var error = "";
            if (on && address.Length > 0) { var door = new TvDoor(() => _conn.State == LinkState.On ? _conn.HttpPort : 0) { Reached = step => _post(() => _log("INFO", "Вход для телевизора: " + StepText(step))) }; error = door.Open(System.Net.IPAddress.Parse(address)); if (error.Length == 0) _door = door; else await door.DisposeAsync().ConfigureAwait(false); }
            var wall = await Task.Run(() => TvFirewall(on && error.Length == 0)).ConfigureAwait(false);
            _post(() => { _addresses = addresses; _doorError = error; if (error.Length > 0) { _log("ERROR", "Вход для телевизора: " + error); _toast(error); } else _log("INFO", !on ? "Вход для телевизора закрыт" : address.Length == 0 ? "Вход для телевизора ждёт домашнюю сеть" : "Вход для телевизора открыт"); if (wall.Length > 0) _log("ERROR", "Вход для телевизора, правило брандмауэра: " + wall); Refresh(); });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _log("ERROR", "Вход для телевизора: " + e.Message)); }
        finally { _dooring.Release(); }
    }
    static string StepText(TvStep step) => step switch { TvStep.Asked => "устройство спросило адрес сайта", TvStep.OpenedByVpn => "первый сайт открылся через VPN", _ => "первый сайт открылся мимо VPN, подключение выключено" };
    /// The three ports of the door, for this program and the home network only.
    static string TvFirewall(bool on) => !OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe ? "" : string.Join("; ", new[]
    {
        LanFirewall.Apply(on, new[] { exe }, udp: true, ruleName: "Zapret KVN TV DNS", tcpPort: TvDoor.DnsPort, udpPort: TvDoor.DnsPort), LanFirewall.Apply(on, new[] { exe }, ruleName: "Zapret KVN TV HTTP", tcpPort: TvDoor.HttpPort), LanFirewall.Apply(on, new[] { exe }, ruleName: "Zapret KVN TV HTTPS", tcpPort: TvDoor.HttpsPort),
    }.Where(e => e.Length > 0));

    void EnsureLogin() { if (_cfg.DeviceLogin is null) _cfg.DeviceLogin = Kvn.Services.Sharing.LanDevices.NewLogin(DateTimeOffset.UtcNow); }

    /// The ports without a password (a TV or a console cannot type one): only the home network reaches them (the firewall rule names the local subnet).
    public bool Open { get => _cfg.LanProxy; set { if (value == _cfg.LanProxy) return; if (value && !On) On = true; _cfg.LanProxy = value; Refresh(); } }

    // ---- the kind of device ----
    /// Without a Wi-Fi adapter the way «by the Wi-Fi of this PC» is the way by address.
    public string Kind { get => _cfg.ShareKind == ShareKinds.Wifi && !_hotspot.Possible ? ShareKinds.Tv : _cfg.ShareKind; set { if (_cfg.ShareKind == value || !ShareKinds.All.Contains(value)) return; _cfg.ShareKind = value; Refresh(); } }
    public Cmd PickCmd => new(p => { var asked = p as string ?? ShareKinds.Phone; if (asked != "other") Kind = asked; else if (IsApp) Kind = ShareKinds.Wifi; });   // «other» = the tile of a device without the program: the access point first
    public bool IsApp => Kind == ShareKinds.Phone; public bool IsOther => !IsApp; public bool IsWifi => Kind == ShareKinds.Wifi; public bool ByAddress => IsOther && !IsWifi; public bool IsDns => Kind == ShareKinds.Dns; public bool WifiInstead => ByAddress && _hotspot.Possible;
    public string AddressNote => IsDns ? "Через VPN пойдут сайты и видео. Прокси и программы на телевизоре не нужны" : _hotspot.Possible ? "По адресу: через VPN пойдут только программы, которые умеют работать через прокси" : _hotspot.Why + ", поэтому устройство подключается по адресу. Через VPN пойдут только программы, которые умеют работать через прокси";
    public bool IsIPhone => Kind == ShareKinds.IPhone; public bool IsComputer => Kind == ShareKinds.Computer; public bool IsTv => Kind == ShareKinds.Tv;
    /// The access point needs the TUN mode: one press switches it on, and a running connection starts again in it.
    public bool NeedsTun => ShareGuide.NeedsTun(Kind, Facts); public Cmd TunCmd => new(() => { _cfg.Tun = true; if (_conn.State == LinkState.On) { _toast("Включаю режим TUN: VPN прервётся на пару секунд"); _reconnect(); } });

    ShareFacts Facts => new(_conn.State == LinkState.On, _cfg.Tun, _hotspot.Possible, _hotspot.On, _cfg.LanProxy, _cfg.ProxyAuthEnabled && _cfg.ProxyAuthPassword.Length > 0 && (_cfg.Tun || !_cfg.SystemProxy), _cfg.TvDns && _doorError.Length == 0);
    public IReadOnlyList<ShareStep> Steps { get; private set; } = Array.Empty<ShareStep>();
    public IReadOnlyList<ShareField> Fields { get; private set; } = Array.Empty<ShareField>();
    public bool HasFields => Fields.Count > 0;
    /// What the right card says while there is nothing to type (see ShareGuide.Missing), and the button that opens the ports for a TV.
    public string Missing { get; private set; } = ""; public bool HasMissing => Missing.Length > 0; public bool ShowOpenButton => IsTv && !Open; public bool ShowEnableButton => ByAddress && !IsTv && !IsDns && !On; public Cmd EnableCmd => new(() => On = true);
    public Cmd OpenCmd => new(() => Open = true);
    public string Obstacle { get; private set; } = ""; public bool HasObstacle => Obstacle.Length > 0;
    /// A second address of this PC, for the case the first is not the home network's; empty when there is one.
    public string OtherAddresses { get; private set; } = ""; public bool HasOtherAddresses => OtherAddresses.Length > 0;
    /// The running core was started before the sharing was switched on: its port opens at the next connection.
    public bool NeedsReconnect { get; private set; }
    public Cmd ReconnectCmd => new(() => _reconnect());

    // ---- the hotspot ----
    public string HotspotButton => _busy ? _step : _hotspot.On ? "Выключить точку доступа" : "Включить точку доступа";
    public bool HotspotIdle => !_busy;
    public string HotspotNote => _busy ? _stepNote : _hotspot.On ? (_hotspot.Clients.Count == 0 ? _refused ? "Устройство не смогло войти. Поднесите его ближе к компьютеру или проверьте пароль" : "Точка доступа работает, устройств пока нет" : "Подключены: " + string.Join(", ", _hotspot.Clients)) : _cfg.Tun ? "Компьютер раздаст свою сеть Wi-Fi, и всё устройство пойдёт через VPN" : "Компьютер раздаст свою сеть Wi-Fi. Через VPN устройства выходят в режиме TUN";
    public Cmd HotspotCmd => Cmd.Async(SwitchHotspotAsync);
    /// What the button and the words beside it say while Windows works: it takes 5 to 15 s, and a button that looked untouched was pressed again (owner 2026-12-24: «кнопка не работает», «очень долго»).
    string _step = "", _stepNote = "";
    async Task SwitchHotspotAsync()
    {
        if (Hotspot is null || _busy) return; bool on = !_hotspot.On; _refused = false; var clock = System.Diagnostics.Stopwatch.StartNew(); TimeSpan network = default;
        _busy = true; _step = on ? "Включаю Wi-Fi…" : "Выключаю…"; _stepNote = on ? "Windows поднимает сеть, обычно это до 15 секунд. Нажимать ещё раз не нужно" : "Сеть выключается"; RaiseHotspot(); _log("INFO", on ? "Точка доступа Wi-Fi: включаю" : "Точка доступа Wi-Fi: выключаю");
        try
        {
            if (!on) await LetGoAsync(); var error = _hotspotError = await Hotspot.SwitchAsync(on); network = clock.Elapsed;
            // the network is there: its code and password are shown at once, a device needs a few seconds to join anyway
            if (on && error.Length == 0) { _hotspot = await Hotspot.ReadAsync(); _step = "Подключаю сеть к интернету…"; _stepNote = "Сеть уже видна, к ней можно подключаться. Интернет появится через несколько секунд"; Refresh(); HotspotChanged?.Invoke(); await RouteHotspotAsync(); }
            _hotspot = await Hotspot.ReadAsync(); if (on && error.Length == 0 && !_hotspot.On) error = _hotspotError = NoSharing;
            _log(error.Length == 0 ? "INFO" : "ERROR", error.Length == 0 ? (on ? FormattableString.Invariant($"Точка доступа Wi-Fi включена за {clock.Elapsed.TotalSeconds:0.0} с (сеть {network.TotalSeconds:0.0} с, выход в интернет {(clock.Elapsed - network).TotalSeconds:0.0} с)") : "Точка доступа Wi-Fi выключена") : "Точка доступа Wi-Fi: " + error); if (error.Length > 0) _toast(error);
        }
        finally { _busy = _leaving = false; Refresh(); HotspotChanged?.Invoke(); }
    }
    /// The hotspot for the page «Устройства» and for a paired phone: the same state and the same switch as the button here.
    public HotspotState HotspotNow => _hotspot;
    public event Action? HotspotChanged;
    public async Task<string> SetHotspotAsync(bool on) { if (_busy) return "Windows ещё занята прошлым переключением, попробуйте через несколько секунд"; if (_hotspot.On != on) await SwitchHotspotAsync(); return _hotspot.On == on ? "" : _hotspotError; }
    public async Task ReadHotspotAsync() { if (Hotspot is null || _busy) return; try { var now = await Hotspot.ReadAsync(); _post(() => { _hotspot = now; if (now.Clients.Count > 0) _refused = false; Refresh(); HotspotChanged?.Invoke(); }); } catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _log("WARN", "Точка доступа Wi-Fi: " + e.Message)); } }
    string _hotspotError = "";
    void RaiseHotspot() => Raise(nameof(HotspotButton), nameof(HotspotIdle), nameof(HotspotNote), nameof(IsApp), nameof(IsOther), nameof(IsWifi), nameof(ByAddress), nameof(WifiInstead), nameof(AddressNote), nameof(NeedsTun), nameof(Missing), nameof(HasMissing), nameof(ShowOpenButton), nameof(ShowEnableButton), nameof(IsDns), nameof(DoorButton));

    // ---- who is connected ----
    public IReadOnlyList<ShareDeviceRow> Devices { get; private set; } = Array.Empty<ShareDeviceRow>();
    public bool HasDevices => Devices.Count > 0;
    /// The addresses of the paired devices: they have rows of their own, with the control. The page sets it.
    public Func<IReadOnlyCollection<string>> Paired { get; set; } = () => Array.Empty<string>();
    HashSet<string> _live = new(); public bool UsesVpn(string address) => _live.Contains(address); public event Action? DevicesChanged;

    /// The page is on the screen: it reads the addresses and the hotspot now, and the list of devices with every reading of the connections; hidden, it costs nothing.
    public void SetActive(bool active)
    {
        _active = active; if (!active) return; Refresh();
        _ = Task.Run(async () =>
        {
            var addresses = LanFirewall.LanAddresses(_conn.TunInterface); HotspotState? hotspot = null;
            try { if (Hotspot is { } h) hotspot = await h.ReadAsync(); } catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _log("WARN", "Точка доступа Wi-Fi: " + e.Message)); }
            _post(() => { _addresses = addresses; if (hotspot is not null) _hotspot = hotspot; Refresh(); });
        });
    }

    /// Called with every reading of the connections (about every two seconds while connected).
    public void OnConnectionsRead() { if (_active) _post(RefreshDevices); }

    /// After a connect: the port may have moved because another program had it.
    public void OnConnected()
    {
        int port = _conn.DevicesPort; if (port > 0 && port != _cfg.DevicesPort) { _cfg.DevicesPort = port; _conn.RequestedDevicesPort = port; _toast($"Порт для устройств сменился на {port}: впишите его на устройствах"); }
        if (_active) Refresh(); _ = RouteHotspotAsync();
    }

    public void Refresh()
    {
        if (On) EnsureLogin(); var facts = Facts; int n = 0; Steps = ShareGuide.Steps(Kind, facts).Select(t => new ShareStep(++n, t)).ToList();
        var address = _addresses.FirstOrDefault() ?? ""; Obstacle = IsDns && _doorError.Length > 0 ? _doorError + ". Закройте её и включите вход ещё раз" : (IsDns ? !_cfg.TvDns : !On && ByAddress) ? "" : ShareGuide.Obstacle(Kind, facts, address.Length > 0);
        OtherAddresses = ByAddress && !IsDns && On && _addresses.Count > 1 ? "Если не подключается, попробуйте другой адрес этого компьютера: " + string.Join(", ", _addresses.Skip(1)) : "";
        NeedsReconnect = On && _conn.State == LinkState.On && ByAddress && !IsDns && (IsTv ? _conn.ActiveShareLan != _cfg.LanProxy : _conn.DevicesPort == 0 || (_cfg.DeviceLogin is { } l && _conn.ActiveDevicePassword != l.Password));
        Missing = ShareGuide.Missing(Kind, facts, On, address.Length > 0);
        Fields = !On && !IsWifi && !IsDns ? Array.Empty<ShareField>() : FieldsFor(address);
        Raise(nameof(On), nameof(Open), nameof(Kind), nameof(IsIPhone), nameof(IsComputer), nameof(IsTv), nameof(Steps), nameof(Fields), nameof(HasFields), nameof(Obstacle), nameof(HasObstacle), nameof(OtherAddresses), nameof(HasOtherAddresses), nameof(NeedsReconnect));
        RaiseHotspot(); RefreshDevices();
    }
    IReadOnlyList<ShareField> FieldsFor(string address)
    {
        ShareField F(string label, string value) => new(label, value, new Cmd(() => { _copy(value); _toast("Скопировано"); }));
        if (IsApp) return Array.Empty<ShareField>();
        if (IsWifi) return _hotspot.On ? new[] { F("Сеть Wi-Fi", _hotspot.Name), F("Пароль сети", _hotspot.Password) } : Array.Empty<ShareField>();
        if (address.Length == 0) return Array.Empty<ShareField>();
        if (IsDns) return Facts.Door ? new[] { F("DNS-сервер", _door?.Address?.ToString() ?? address) } : Array.Empty<ShareField>();
        if (IsTv) return _cfg.LanProxy ? new[] { F("Адрес", address), F("Порт", (_conn.State == LinkState.On && _conn.UserHttpPort > 0 ? _conn.UserHttpPort : _cfg.ProxyHttpPort).ToString()) } : Array.Empty<ShareField>();
        if (_cfg.DeviceLogin is not { } login) return Array.Empty<ShareField>();
        int port = _conn.DevicesPort > 0 ? _conn.DevicesPort : _cfg.DevicesPort;
        return new[] { F(IsIPhone ? "Сервер" : "Адрес", address), F("Порт", port.ToString()), F("Логин", login.User), F("Пароль", login.Password) };
    }

    void RefreshDevices()
    {
        var now = DateTimeOffset.UtcNow; var own = _addresses.ToHashSet(); var paired = Paired(); var seen = _conn.LanDevices.Snapshot().Concat((_door?.Guests ?? Array.Empty<TvGuest>()).Where(g => now - g.LastSeen < Kvn.Services.Sharing.LanDevices.Window).Select(g => new LanDevice(g.Address, LanDeviceWay.Dns, g.LastSeen, g.Connections))).Where(d => !own.Contains(d.Address)).DistinctBy(d => d.Address).ToList();
        _live = seen.Where(d => d.Connections > 0 || now - d.LastSeen < Kvn.Services.Sharing.LanDevices.Fresh).Select(d => d.Address).ToHashSet();
        var rows = seen.Where(d => !paired.Contains(d.Address)).Select(d => { bool live = d.Connections > 0 || now - d.LastSeen < Kvn.Services.Sharing.LanDevices.Fresh; return new ShareDeviceRow(d.Address, ShareGuide.WayText(d.Way), live ? "подключено" : ShareGuide.Ago(now - d.LastSeen), live); }).ToList();
        var key = string.Join("|", rows) + "/" + string.Join("|", paired.Where(_live.Contains).Order()); if (key == _deviceKey && Devices.Count == rows.Count) return; _deviceKey = key; Devices = rows; Raise(nameof(Devices), nameof(HasDevices)); DevicesChanged?.Invoke();
    }

    /// Another password for the devices: the old one stops at the next connection.
    public Cmd NewPasswordCmd => new(() => { _cfg.DeviceLogin = Kvn.Services.Sharing.LanDevices.NewLogin(DateTimeOffset.UtcNow); _log("INFO", "Пароль для устройств сети сменён"); Refresh(); });
}