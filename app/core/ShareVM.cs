using Kvn.Services;
using Kvn.Services.Sharing;
namespace Kvn.Core;

/// The Wi-Fi hotspot of this PC as the page needs it; the window project implements it (WinRT), a test or a picture run gives its own.
public interface IHotspot
{
    Task<HotspotState> ReadAsync();
    /// Turn it on or off; empty = done, else the reason in words.
    Task<string> SwitchAsync(bool on);
}
/// `Why`: why there is no hotspot on this PC (no Wi-Fi adapter, forbidden by the system), empty = possible. `Clients`: the devices on it now.
public sealed record HotspotState(bool Possible, string Why, bool On, string Name, string Password, IReadOnlyList<string> Clients)
{ public static readonly HotspotState None = new(false, "У этого компьютера нет Wi-Fi", false, "", "", Array.Empty<string>()); }

public sealed record ShareStep(int Number, string Text);
/// One thing to type on the other device, with its copy button.
public sealed record ShareField(string Label, string Value, Cmd Copy);
public sealed record ShareDeviceRow(string Name, string Detail, string State, bool Live);

/// The «Раздать VPN» page (owner 2026-12-21): the person picks what they want to connect, gets the steps for exactly that device and what to type, and sees the device appear when it works.
/// The rules are in `ShareGuide`, `LanDevices` and `PhoneShare`; this class keeps the settings, the running core and the page in step.
public sealed class ShareVM : Obs
{
    readonly Settings _cfg; readonly ConnectionService _conn; readonly Action<string> _toast; readonly Action<string, string> _log; readonly Action<string> _copy; readonly Action<Action> _post; readonly Action _reconnect;
    HotspotState _hotspot = HotspotState.None; bool _busy, _active; IReadOnlyList<string> _addresses = Array.Empty<string>(); string _deviceKey = "";

    public ShareVM(Settings cfg, ConnectionService conn, Action<string> toast, Action<string, string> log, Action<string> copy, Action<Action> post, Action reconnect)
    {
        _cfg = cfg; _conn = conn; _toast = toast; _log = log; _copy = copy; _post = post; _reconnect = reconnect;
        conn.DeviceLogin = () => On && cfg.DeviceLogin is { } l ? (l.User, l.Password) : null; conn.RequestedDevicesPort = cfg.DevicesPort;
        cfg.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Settings.ShareVpn) or nameof(Settings.LanProxy) or nameof(Settings.Tun) or nameof(Settings.ProxyAuthEnabled) or nameof(Settings.SystemProxy)) Refresh(); };
    }

    public IHotspot? Hotspot { get; set; }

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
    void EnsureLogin() { if (_cfg.DeviceLogin is null) _cfg.DeviceLogin = Kvn.Services.Sharing.LanDevices.NewLogin(DateTimeOffset.UtcNow); }

    /// The ports without a password (a TV or a console cannot type one): only the home network reaches them (the firewall rule names the local subnet).
    public bool Open { get => _cfg.LanProxy; set { if (value == _cfg.LanProxy) return; if (value && !On) On = true; _cfg.LanProxy = value; Refresh(); } }

    // ---- the kind of device ----
    public string Kind { get => _cfg.ShareKind; set { if (_cfg.ShareKind == value || !ShareKinds.All.Contains(value)) return; _cfg.ShareKind = value; Refresh(); } }
    public Cmd PickCmd => new(p => Kind = p as string ?? ShareKinds.Phone);
    public bool IsPhone => Kind == ShareKinds.Phone; public bool IsIPhone => Kind == ShareKinds.IPhone; public bool IsComputer => Kind == ShareKinds.Computer; public bool IsTv => Kind == ShareKinds.Tv;
    public bool ShowHotspot => IsTv && _hotspot.Possible;

    ShareFacts Facts => new(_conn.State == LinkState.On, _cfg.Tun, _hotspot.Possible, _hotspot.On, _cfg.LanProxy, _cfg.ProxyAuthEnabled && _cfg.ProxyAuthPassword.Length > 0 && (_cfg.Tun || !_cfg.SystemProxy));
    public IReadOnlyList<ShareStep> Steps { get; private set; } = Array.Empty<ShareStep>();
    public IReadOnlyList<ShareField> Fields { get; private set; } = Array.Empty<ShareField>();
    public bool HasFields => Fields.Count > 0;
    /// What the right card says while there is nothing to type (see ShareGuide.Missing), and the button that opens the ports for a TV.
    public string Missing { get; private set; } = ""; public bool HasMissing => Missing.Length > 0; public bool ShowOpenButton => IsTv && !_hotspot.Possible && !Open;
    public Cmd OpenCmd => new(() => Open = true);
    public bool ShowNewPassword => HasFields && (IsIPhone || IsComputer);
    public string Obstacle { get; private set; } = ""; public bool HasObstacle => Obstacle.Length > 0;
    /// A second address of this PC, for the case the first is not the home network's; empty when there is one.
    public string OtherAddresses { get; private set; } = ""; public bool HasOtherAddresses => OtherAddresses.Length > 0;
    /// The running core was started before the sharing was switched on: its port opens at the next connection.
    public bool NeedsReconnect { get; private set; }
    public Cmd ReconnectCmd => new(() => _reconnect());

    // ---- the hotspot ----
    public string HotspotButton => _busy ? "Подождите…" : _hotspot.On ? "Выключить точку доступа" : "Включить точку доступа";
    public bool HotspotIdle => !_busy;
    public string HotspotNote => _hotspot.On ? (_hotspot.Clients.Count == 0 ? "Точка доступа работает, устройств пока нет" : "Подключены: " + string.Join(", ", _hotspot.Clients)) : "Компьютер раздаст свою сеть Wi-Fi, и всё устройство пойдёт через VPN";
    public Cmd HotspotCmd => Cmd.Async(SwitchHotspotAsync);
    async Task SwitchHotspotAsync()
    {
        if (Hotspot is null || _busy) return; bool on = !_hotspot.On; _busy = true; RaiseHotspot();
        try { var error = _hotspotError = await Hotspot.SwitchAsync(on); _hotspot = await Hotspot.ReadAsync(); _log(error.Length == 0 ? "INFO" : "ERROR", error.Length == 0 ? (on ? "Точка доступа Wi-Fi включена" : "Точка доступа Wi-Fi выключена") : "Точка доступа Wi-Fi: " + error); if (error.Length > 0) _toast(error); }
        finally { _busy = false; Refresh(); HotspotChanged?.Invoke(); }
    }
    /// The hotspot for the page «Устройства» and for a paired phone: the same state and the same switch as the button here.
    public HotspotState HotspotNow => _hotspot;
    public event Action? HotspotChanged;
    public async Task<string> SetHotspotAsync(bool on) { if (_busy) return "Windows ещё занята прошлым переключением, попробуйте через несколько секунд"; if (_hotspot.On != on) await SwitchHotspotAsync(); return _hotspot.On == on ? "" : _hotspotError; }
    public async Task ReadHotspotAsync() { if (Hotspot is null || _busy) return; try { var now = await Hotspot.ReadAsync(); _post(() => { _hotspot = now; Refresh(); HotspotChanged?.Invoke(); }); } catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _log("WARN", "Точка доступа Wi-Fi: " + e.Message)); } }
    string _hotspotError = "";
    void RaiseHotspot() => Raise(nameof(HotspotButton), nameof(HotspotIdle), nameof(HotspotNote), nameof(ShowHotspot), nameof(Missing), nameof(HasMissing), nameof(ShowOpenButton), nameof(ShowNewPassword));

    // ---- who is connected ----
    public IReadOnlyList<ShareDeviceRow> Devices { get; private set; } = Array.Empty<ShareDeviceRow>();
    public bool NoDevices => Devices.Count == 0;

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
        if (_active) Refresh();
    }

    public void Refresh()
    {
        if (On) EnsureLogin(); var facts = Facts; int n = 0; Steps = ShareGuide.Steps(Kind, facts).Select(t => new ShareStep(++n, t)).ToList();
        var address = _addresses.FirstOrDefault() ?? ""; Obstacle = !On && !(IsTv && _hotspot.Possible) ? "" : ShareGuide.Obstacle(Kind, facts, address.Length > 0 || _hotspot.On);
        OtherAddresses = !HotspotTv && _addresses.Count > 1 && !IsPhone ? "Если не подключается, попробуйте другой адрес этого компьютера: " + string.Join(", ", _addresses.Skip(1)) : "";
        NeedsReconnect = On && _conn.State == LinkState.On && !HotspotTv && (IsTv ? _conn.ActiveShareLan != _cfg.LanProxy : _conn.DevicesPort == 0 || (_cfg.DeviceLogin is { } l && _conn.ActiveDevicePassword != l.Password));
        Missing = ShareGuide.Missing(Kind, facts, On, address.Length > 0);
        Fields = !On && !HotspotTv ? Array.Empty<ShareField>() : FieldsFor(address);
        Raise(nameof(On), nameof(Open), nameof(Kind), nameof(IsPhone), nameof(IsIPhone), nameof(IsComputer), nameof(IsTv), nameof(Steps), nameof(Fields), nameof(HasFields), nameof(Obstacle), nameof(HasObstacle), nameof(OtherAddresses), nameof(HasOtherAddresses), nameof(NeedsReconnect));
        RaiseHotspot(); RefreshDevices();
    }
    bool HotspotTv => IsTv && _hotspot.Possible;

    IReadOnlyList<ShareField> FieldsFor(string address)
    {
        ShareField F(string label, string value) => new(label, value, new Cmd(() => { _copy(value); _toast("Скопировано"); }));
        if (IsPhone) return Array.Empty<ShareField>();
        if (HotspotTv) return _hotspot.On ? new[] { F("Сеть Wi-Fi", _hotspot.Name), F("Пароль сети", _hotspot.Password) } : Array.Empty<ShareField>();
        if (address.Length == 0) return Array.Empty<ShareField>();
        if (IsTv) return _cfg.LanProxy ? new[] { F("Адрес", address), F("Порт", (_conn.State == LinkState.On && _conn.UserHttpPort > 0 ? _conn.UserHttpPort : _cfg.ProxyHttpPort).ToString()) } : Array.Empty<ShareField>();
        if (_cfg.DeviceLogin is not { } login) return Array.Empty<ShareField>();
        int port = _conn.DevicesPort > 0 ? _conn.DevicesPort : _cfg.DevicesPort;
        return new[] { F(IsIPhone ? "Сервер" : "Адрес", address), F("Порт", port.ToString()), F("Логин", login.User), F("Пароль", login.Password) };
    }

    void RefreshDevices()
    {
        var now = DateTimeOffset.UtcNow; var own = _addresses.ToHashSet();
        var rows = _conn.LanDevices.Snapshot().Where(d => !own.Contains(d.Address)).Select(d => { bool live = d.Connections > 0 || now - d.LastSeen < Kvn.Services.Sharing.LanDevices.Fresh; return new ShareDeviceRow(d.Address, ShareGuide.WayText(d.Way), live ? "подключено" : ShareGuide.Ago(now - d.LastSeen), live); }).ToList();
        var key = string.Join("|", rows); if (key == _deviceKey && Devices.Count == rows.Count) return; _deviceKey = key; Devices = rows; Raise(nameof(Devices), nameof(NoDevices));
    }

    /// Another password for the devices: the old one stops at the next connection.
    public Cmd NewPasswordCmd => new(() => { _cfg.DeviceLogin = Kvn.Services.Sharing.LanDevices.NewLogin(DateTimeOffset.UtcNow); _log("INFO", "Пароль для устройств сети сменён"); Refresh(); });
}
