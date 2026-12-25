using Kvn.Services;
using System.Text.Json.Nodes;
using Kvn.Link;
using Kvn.Services.Sharing;
namespace Kvn.Core;

public sealed record DeviceRow(string Id, string Name, string Glyph, string Detail, bool Online, bool Picked, Cmd Pick, Cmd Forget);
public sealed record FoundRow(string Name, string Glyph, string Detail, Cmd Pair);
public sealed record RemoteServerRow(string Id, string Name, string Country, string Detail, string PingText, bool Current, Cmd Use) { public override string ToString() => Name; }   // what a screen reader says of the row

/// The page «Устройства» (owner 2026-12-22; since 2026-12-24 the one page for everything between devices, `ShareVM` is its other half): the paired phones and PCs of the home, the control of the picked one, the pairing. The channel is `LinkHub`; it speaks from the thread pool, so everything it says goes through `_post`.
public sealed class DevicesVM : Obs
{
    readonly Settings _cfg; readonly ShareVM _share; readonly Func<LinkHub> _open; readonly Action<string> _toast; readonly Action<Action> _post; readonly object _lock = new();
    LinkHub? _hub; bool _active, _finding; volatile bool _windowShown = true; string _picked = ""; LinkPairingSession? _pairing; CancellationTokenSource? _inviteEnd;

    public DevicesVM(Settings cfg, ShareVM share, Func<LinkHub> open, bool hasPeers, Action<string> toast, Action<Action> post)
    {
        _cfg = cfg; _share = share; _open = open; _toast = toast; _post = post; HasPeers = hasPeers;
        share.HotspotChanged += RaiseHotspot; share.Paired = () => _hub?.Peers.Select(p => p.Address).ToList() ?? new List<string>(); share.DevicesChanged += RefreshPeers; cfg.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Settings.AllowControl)) Raise(nameof(Allow)); };
    }

    /// Opens the door of this PC; the second call does nothing. From any thread.
    public void EnsureOpen()
    {
        lock (_lock)
        {
            if (_hub is not null) return; var hub = _open();
            hub.Changed += () => _post(RefreshPeers); hub.PairingStarted += s => _post(() => ShowPairing(s)); hub.News += (id, what, news) => _post(() => OnNews(id, what, news)); hub.Visible = _windowShown; _hub = hub;
        }
        _post(RefreshPeers);
    }

    /// The window is on the screen, whatever page it shows: strangers of the home network see this PC and may ask to pair, because the digits stand over every page (MainWindow, PairLayer). In the tray or minimized nobody could compare them: then nobody may ask.
    public void SetWindowShown(bool shown) { _windowShown = shown; if (_hub is { } hub) hub.Visible = shown; }

    /// The page is open: the picked device sends its live state. Said by the window (MainWindow.Go), never by Loaded/Unloaded: a page kept in the tree is loaded once, ahead, and never unloaded
    /// (until 1.0.14 this PC took a pairing with another page on the screen, and the person never saw the digits, owner 2026-12-24).
    public void SetActive(bool active)
    {
        if (_active == active) return; _active = active;
        if (!active) { HideInvite(); if (Picked is { Online: true }) { var id = _picked; _ = Quiet(() => _hub!.AskAsync(id, "state.watch", new JsonObject { ["on"] = false })); } _watched = ""; return; }
        RaiseHotspot(); _ = _share.ReadHotspotAsync(); _ = Task.Run(() => { try { EnsureOpen(); } catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _toast("Связь с устройствами не работает: " + e.Message)); } });
    }
    static async Task Quiet(Func<Task> run) { try { await run().ConfigureAwait(false); } catch (Exception e) when (e is not OutOfMemoryException) { } }

    public bool Allow { get => _cfg.AllowControl; set => _cfg.AllowControl = value; }

    // ---- the paired devices ----
    public bool HasPeers { get; private set; } public bool NoPeers => !HasPeers; public bool HasAny => HasPeers || _share.HasDevices;
    /// What few people need stands folded at the bottom of the page.
    public bool MoreShown { get; private set; } public string MoreButton => MoreShown ? "Скрыть дополнительное" : "Дополнительно"; public Cmd MoreCmd => new(() => { MoreShown = !MoreShown; Raise(nameof(MoreShown), nameof(MoreButton)); });
    public IReadOnlyList<DeviceRow> Peers { get; private set; } = Array.Empty<DeviceRow>();
    DeviceRow? Picked => Peers.FirstOrDefault(p => p.Id == _picked);
    static string GlyphOf(string kind) => kind == "android" ? "\uE8EA" : "\uE7F8";

    void RefreshPeers()
    {
        if (_hub is not { } hub) return; var peers = hub.Peers; if (peers.All(p => p.Id != _picked)) { _picked = peers.FirstOrDefault(p => hub.IsOnline(p.Id))?.Id ?? peers.FirstOrDefault()?.Id ?? ""; ClearRemote(); }
        Peers = peers.Select(p => { bool on = hub.IsOnline(p.Id); return new DeviceRow(p.Id, p.Name, GlyphOf(p.Kind), (on ? "На связи" : p.Kind == "android" ? "Не на связи: включите на телефоне VPN или откройте приложение" : "Не на связи") + (_share.UsesVpn(p.Address) ? ". Выходит в интернет через этот компьютер" : ""), on, p.Id == _picked, new Cmd(() => Pick(p.Id)), new Cmd(() => Forget(p))); }).ToList();
        HasPeers = Peers.Count > 0; Raise(nameof(Peers), nameof(HasPeers), nameof(NoPeers), nameof(HasAny)); if (Picked is not { Online: true }) { _watched = ""; ClearRemote(); } RaiseRemote(); _ = WatchPicked();
    }
    void Pick(string id) { if (id == _picked) return; var old = _picked; if (_hub is { } hub && hub.IsOnline(old)) _ = Quiet(() => hub.AskAsync(old, "state.watch", new JsonObject { ["on"] = false })); _picked = id; _watched = ""; ClearRemote(); RefreshPeers(); }
    /// The person has forgotten a device: its way into the internet through this PC ends too.
    public event Action<LinkPeer>? Forgotten;
    void Forget(LinkPeer p) { _hub?.Forget(p.Id); Forgotten?.Invoke(p); _toast($"«{p.Name}» больше не управляет этим компьютером"); }

    // ---- the picked device ----
    JsonObject? _state; double _down, _up; string _watched = "", _query = ""; IReadOnlyList<JsonObject> _servers = Array.Empty<JsonObject>(); IReadOnlyDictionary<string, string> _subs = new Dictionary<string, string>(); bool _listed;
    void ClearRemote() { _state = null; _down = _up = 0; _listed = false; _servers = Array.Empty<JsonObject>(); Servers = Array.Empty<RemoteServerRow>(); }

    async Task WatchPicked()
    {
        if (!_active || _hub is not { } hub || Picked is not { Online: true } || _watched == _picked) return; var id = _watched = _picked;
        try { var state = await hub.AskAsync(id, "state.watch", new JsonObject { ["on"] = true }) as JsonObject; _post(() => { if (_picked == id) { _state = state; RaiseRemote(); } }); await LoadServers(id); }
        catch (Exception e) when (e is not OutOfMemoryException) { _post(() => { if (_watched == id) _watched = ""; }); }
    }
    async Task LoadServers(string id)
    {
        if (await _hub!.AskAsync(id, "servers.list") is not JsonObject list) return;
        var servers = (list["servers"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new(); var subs = (list["subs"] as JsonArray)?.OfType<JsonObject>().Where(s => s.Text("id") is not null).GroupBy(s => s.Text("id")!).ToDictionary(g => g.Key, g => g.First().Text("name") ?? "") ?? new();
        _post(() => { if (_picked != id) return; _servers = servers; _subs = subs; _listed = true; Filter(); });
    }
    void OnNews(string id, string what, JsonObject news)
    {
        if (id != _picked) return;
        if (what == "state") { var before = CurrentId; _state = news; if (Vpn != "on") _down = _up = 0; RaiseRemote(); if (before != CurrentId) Filter(); }
        else if (what == "live") { _down = Real(news, "down"); _up = Real(news, "up"); Raise(nameof(RemoteSpeed)); }
        else if (what == "servers" && _active) _ = Quiet(() => LoadServers(id));
    }
    static double Real(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;

    string Vpn => _state?.Text("vpn") ?? ""; JsonObject? Current => _state?["server"] as JsonObject; string CurrentId => Current?.Text("id") ?? "";
    public bool HasRemote => Picked is { Online: true } && _state is not null; public string RemoteName => Picked?.Name ?? "";
    public bool RemoteDenied => HasRemote && !_state!.Flag("control"); public bool RemoteAllowed => HasRemote && !RemoteDenied;
    public string RemoteState => Vpn switch { "on" => "VPN подключён", "connecting" => "Подключается…", "stopping" => "Отключается…", "off" when Failed => "VPN не подключился", "off" => "VPN выключен", _ => "" };
    /// The device tried the server that is still chosen, and it did not answer (until 1.0.23 the page said only «VPN выключен», owner's PC and phone, 2026-12-25). An older version does not say it.
    bool Failed => _state?.Flag("failed") == true;
    public string RemoteServer => Current?.Text("name") is { } name ? ServerNaming.WithoutFlag(name) : "Сервер не выбран";
    public string RemoteSpeed => Vpn == "on" ? $"↓ {SpeedFormat.Number(_down, _cfg.SpeedUnitIndex)} · ↑ {SpeedFormat.WithUnit(_up, _cfg.SpeedUnitIndex)}" : Vpn == "off" && Failed ? "Выберите другой сервер или попробуйте ещё раз" : "";
    public string RemoteButton => Vpn switch { "on" => "Отключить", "connecting" => "Отменить", _ => "Подключить" }; public bool RemoteReady => RemoteAllowed && Vpn != "stopping";
    public Cmd RemoteToggleCmd => new(() => _ = Command(Vpn is "on" or "connecting" ? "vpn.off" : "vpn.on"));
    public Cmd RemotePingCmd => new(() => _ = Command("ping.start"));
    void RaiseRemote() => Raise(nameof(HasRemote), nameof(RemoteName), nameof(RemoteDenied), nameof(RemoteAllowed), nameof(RemoteState), nameof(RemoteServer), nameof(RemoteSpeed), nameof(RemoteButton), nameof(RemoteReady), nameof(Servers), nameof(ServersNote));

    async Task Command(string method, JsonObject? args = null)
    {
        if (_hub is not { } hub) return; var id = _picked;
        try { var answer = await hub.AskAsync(id, method, args) as JsonObject; _post(() => { if (_picked == id && answer?["vpn"] is not null) { _state = answer; RaiseRemote(); Filter(); } else if (method == "ping.start") _toast(answer?.Flag("busy") == true ? "Проверка уже идёт" : answer?.Number("count") is 0 ? "Проверять сейчас нечего: пинги свежие" : "Проверяю пинг серверов"); }); }
        catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _toast(Words(e))); }
    }
    static string Words(Exception e) => e is LinkRefusedException r ? r.Code switch { "denied" => "На том устройстве запрещено управление", "unpaired" => "То устройство вас забыло: добавьте его заново", "no-server" => "На том устройстве нет такого сервера", "vpn-off" => "Пинг телефона проверяется при включённом на нём VPN", "consent" => "Откройте приложение на телефоне и один раз разрешите VPN", "unknown" => "На том устройстве старая версия приложения", _ => "Устройство не смогло выполнить команду" } : "Устройство не отвечает";

    public string Query { get => _query; set { if (Set(ref _query, value ?? "")) Filter(); } }
    public IReadOnlyList<RemoteServerRow> Servers { get; private set; } = Array.Empty<RemoteServerRow>();
    public string ServersNote => !_listed ? "Список серверов загружается" : _servers.Count == 0 ? "На устройстве нет серверов" : Servers.Count == 0 ? "Ничего не найдено" : $"Серверов: {Servers.Count}";
    /// «VLESS gRPC TLS · Моя подписка»; a subscription named after its protocol is not said twice («vless · VLESS», owner's picture 2026-12-25). A phone before 0.7.21 sends the bare word of the core.
    public static string Detail(string proto, string sub)
    {
        proto = proto switch { "vless" => "VLESS", "vmess" => "VMess", "trojan" => "Trojan", "hysteria2" => "Hysteria2", "naive" => "NaiveProxy", "shadowsocks" => "Shadowsocks", "wireguard" => "WireGuard", "tuic" => "TUIC", _ => proto };
        return sub.Length == 0 || proto.StartsWith(sub, StringComparison.OrdinalIgnoreCase) ? proto : proto.Length == 0 ? sub : proto + " · " + sub;
    }
    void Filter()
    {
        var words = _query.Split(' ', StringSplitOptions.RemoveEmptyEntries); var current = CurrentId;
        Servers = _servers.Where(s => s.Text("id") is not null).Select(s => (Row: s, Sub: _subs.GetValueOrDefault(s.Text("sub") ?? "", ""))).Where(x => words.All(w => $"{x.Row.Text("name")} {x.Row.Text("proto")} {x.Sub}".Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Row.Text("id") == current).ThenByDescending(x => x.Row.Flag("fav")).Select(x =>
            {
                var id = x.Row.Text("id")!; var ping = x.Row.Number("ping") ?? 0; var name = x.Row.Text("name") ?? ""; return new RemoteServerRow(id, ServerNaming.WithoutFlag(name), x.Row.Text("country") is { Length: 2 } country ? country : ServerMapper.Country(name), Detail(x.Row.Text("proto") ?? "", x.Sub),
                    ping is > 0 and < 9999 ? $"{ping} мс" : "", id == current, new Cmd(() => _ = Command("server.select", new JsonObject { ["server"] = id })));
            }).ToList();
        Raise(nameof(Servers), nameof(ServersNote));
    }

    // ---- a new device ----
    public IReadOnlyList<FoundRow> Found { get; private set; } = Array.Empty<FoundRow>(); public string FindNote { get; private set; } = ""; public bool HasFindNote => FindNote.Length > 0; public bool NotFinding => !_finding;
    public Cmd FindCmd => Cmd.Async(FindAsync);
    async Task FindAsync()
    {
        // off the window's thread: listing the network cards and opening the sockets held the window for 544 ms on the owner's PC (2026-12-23)
        if (_finding || _hub is not { } hub) return; _finding = true; Found = Array.Empty<FoundRow>(); FindNote = "Ищу устройства в домашней сети…"; RaiseFound();
        try
        {
            var found = (await Task.Run(() => hub.FindAsync(TimeSpan.FromSeconds(3)))).Where(d => hub.Peers.All(p => p.Id != d.Id)).ToList();
            _post(() => { Found = found.Select(d => new FoundRow(d.Name, GlyphOf(d.Kind), d.Address.ToString(), Cmd.Async(() => PairWith(d)))).ToList(); FindNote = Found.Count > 0 ? "" : "Никого не видно. Откройте на другом устройстве Zapret KVN, страницу «Устройства», и проверьте, что оба в одной сети"; });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _post(() => FindNote = "Поиск не удался: " + e.Message); }
        finally { _post(() => { _finding = false; RaiseFound(); }); }
    }
    void RaiseFound() => Raise(nameof(Found), nameof(FindNote), nameof(HasFindNote), nameof(NotFinding));
    async Task PairWith(LinkFound d) { try { await _hub!.PairAsync(d); _post(() => _toast($"Жду ответа: «{d.Name}»")); } catch (Exception e) when (e is not OutOfMemoryException) { _post(() => _toast(Words(e))); } }

    public byte[]? InvitePng { get; private set; } public bool InviteVisible => InvitePng is not null; public bool InviteHidden => InvitePng is null;
    /// The door is opened by the page in the background: a press that comes before it is ready waits for it instead of doing nothing. The addresses of the PC are read off the window's thread.
    public Cmd InviteCmd => Cmd.Async(async () =>
    {
        byte[]? png; try { png = await Task.Run(() => { EnsureOpen(); return _hub is { } hub ? QrCode.Encode(hub.NewInvite()).ToPng() : null; }); } catch (Exception e) when (e is not OutOfMemoryException) { _toast("Код не готов: " + e.Message); return; }
        if (png is null) return; InvitePng = png; Raise(nameof(InvitePng), nameof(InviteVisible), nameof(InviteHidden)); _inviteEnd?.Cancel(); var end = _inviteEnd = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromMinutes(5), end.Token).ContinueWith(t => { if (!t.IsCanceled) _post(() => { if (ReferenceEquals(_inviteEnd, end)) HideInvite(); }); }, TaskScheduler.Default);
    });
    public Cmd HideInviteCmd => new(HideInvite);
    void HideInvite() { _inviteEnd?.Cancel(); _hub?.HideInvite(); if (InvitePng is null) return; InvitePng = null; Raise(nameof(InvitePng), nameof(InviteVisible), nameof(InviteHidden)); }

    void ShowPairing(LinkPairingSession s) { _pairing = s; s.Changed += () => _post(() => PairingMoved(s)); PairingMoved(s); }
    void PairingMoved(LinkPairingSession s)
    {
        if (!ReferenceEquals(_pairing, s)) return;
        if (s.Status == PairingStatus.Paired) { _pairing = null; HideInvite(); Found = Array.Empty<FoundRow>(); FindNote = ""; RaiseFound(); _toast($"«{s.PeerName}» добавлено"); RefreshPeers(); }
        else if (s.Status == PairingStatus.Failed) { _pairing = null; _toast("Не добавлено: " + s.Why); }
        Raise(nameof(Comparing), nameof(PairDigits), nameof(PairTitle), nameof(PairNote), nameof(PairUnanswered));
    }
    public bool Comparing => _pairing is { Status: PairingStatus.Compare }; public bool PairUnanswered => Comparing && !_pairing!.Confirmed;
    public string PairDigits => _pairing?.Digits ?? ""; public string PairTitle => _pairing is { } s ? $"Добавить «{s.PeerName}»?" : "";
    public string PairNote => _pairing?.Confirmed == true ? "Теперь подтвердите на другом устройстве" : "На другом устройстве должны быть те же цифры. Если они отличаются, нажмите «Отмена»";
    public Cmd ConfirmCmd => new(() => _pairing?.Confirm()); public Cmd RejectCmd => new(() => _pairing?.Reject());

    // ---- the hotspot: its Wi-Fi code; the switch and the words are ShareVM's ----
    string _wifiKey = ""; public bool HotspotOn => _share.HotspotNow is { Possible: true, On: true }; public byte[]? WifiPng { get; private set; }
    void RaiseHotspot()
    {
        var hot = _share.HotspotNow; var key = HotspotOn ? WifiCode.Text(hot.Name, hot.Password) : ""; if (key != _wifiKey) { _wifiKey = key; try { WifiPng = key.Length == 0 ? null : QrCode.Encode(key).ToPng(); } catch (ArgumentException) { WifiPng = null; } }
        Raise(nameof(HotspotOn), nameof(WifiPng));
    }
}
