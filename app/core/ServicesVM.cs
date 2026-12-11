using System.Collections.ObjectModel;
using Kvn.Services;
using Kvn.Slots;
namespace Kvn.Core;

/// One service of the page «Сервисы»: a switch, which server it uses and a way to pin one.
public sealed class ServiceRow : Obs
{
    readonly ServicesVM _owner; bool _on; string _server = "Сервер: Авто", _now = "";
    public ServiceRow(ServicesVM owner, SlotSpec spec) { _owner = owner; Spec = spec; PickCmd = new Cmd(() => _owner.Pick(this)); AutoCmd = new Cmd(() => _owner.Unpin(this)); }
    public SlotSpec Spec { get; }
    public string Id => Spec.Id;
    public string Title => Spec.Title;
    public string Covers => Spec.Id switch { "youtube" => "YouTube в браузере и приложениях", "ai" => "ChatGPT, Claude, Gemini, Perplexity и другие", _ => "Telegram Desktop и его сборки" };
    public bool Enabled { get => _on; set { if (_on == value) return; _on = value; Raise(); Raise(nameof(PickVisible)); _owner.Toggled(this, value); } }
    /// Sets the switch without writing anything (the page is refreshing from the config).
    public void Show(bool on) { if (_on == on) return; _on = on; Raise(nameof(Enabled)); Raise(nameof(PickVisible)); }
    public bool PickVisible => _on;
    public string ServerText { get => _server; set => Set(ref _server, value); }
    /// Country codes of the pinned server and of the one carrying the service now (their flags stand before the names; owner 2026-12-11 «flags must be everywhere»).
    string _serverCc = "", _nowCc = "";
    public string ServerCountry { get => _serverCc; set { if (Set(ref _serverCc, value)) Raise(nameof(HasServerFlag)); } } public bool HasServerFlag => _serverCc.Length > 0;
    public string NowCountry { get => _nowCc; set { if (Set(ref _nowCc, value)) Raise(nameof(HasNowFlag)); } } public bool HasNowFlag => _nowCc.Length > 0 && HasNow;
    /// While connected: which server carries the service right now.
    public string NowText { get => _now; set { if (Set(ref _now, value)) Raise(nameof(HasNow), nameof(HasNowFlag)); } }
    public bool HasNow => _now.Length > 0;
    bool _pinned; public bool Pinned { get => _pinned; set => Set(ref _pinned, value); }
    public Cmd PickCmd { get; }
    public Cmd AutoCmd { get; }
}

/// A server in the picker of a service.
public sealed class PickItem
{
    public string Id { get; init; } = ""; public string Name { get; init; } = ""; public string Group { get; init; } = ""; public string Proto { get; init; } = ""; public string PingText { get; init; } = ""; public string SpeedText { get; init; } = "";
    /// The row looks like the main server table (owner 2026-12-11: «show the servers like on the main screen, nicely», «flags must be everywhere»): flag, name, protocol, core, coloured ping and speed.
    public string Country { get; init; } = ""; public string Core { get; init; } = ""; public string PingKind { get; init; } = "none"; public string SpeedKind { get; init; } = "none";
    public bool HasPing => PingKind != "none";
    /// The main connection runs on it now (green dot), or the service is pinned to it already.
    public bool IsMain { get; init; } public bool IsPinned { get; init; }
}

/// The picker dialog: servers that can carry a service (AWG has no helper for it yet; NaiveProxy has its own naive.exe per service).
public sealed class ServicePickVM : Obs
{
    PickItem? _sel;
    public string Hint { get; init; } = "";
    public ObservableCollection<PickItem> Items { get; } = new();
    /// No server fits (no subscription loaded yet, or none with a core that can carry the service): the page says so instead of showing a blank list.
    public bool IsEmpty => Items.Count == 0;
    public PickItem? Selected { get => _sel; set => Set(ref _sel, value); }
}

/// The page «Сервисы» (port of `ui/services_page.py`; docs/SERVICE_SLOTS.md): a service gets its own server next to the main one. Ticking WRITES the slot blocks into the active sing-box JSON (visible and editable on the
/// routing pages, owner 2026-11-16); «Авто» picks the best free server itself, a pinned server wins while it is good.
public sealed class ServicesVM : Obs
{
    readonly SlotController _controller; readonly ConnectionService _conn; readonly Func<IDialogs?> _dialogs; readonly Func<IReadOnlyList<ServerItem>> _servers; readonly Func<Dictionary<string, string>> _getPins; readonly Action<Dictionary<string, string>> _setPins;
    readonly Action<string> _toast; readonly Action<string, string, string> _log; readonly Action<Action> _post; readonly Func<Task> _reconnect; bool _refreshing;
    public ObservableCollection<ServiceRow> Rows { get; } = new();
    public ServicesVM(SlotController controller, ConnectionService conn, Func<IDialogs?> dialogs, Func<IReadOnlyList<ServerItem>> servers, Func<Dictionary<string, string>> getPins, Action<Dictionary<string, string>> setPins, Action<string> toast, Action<string, string, string> log, Action<Action> post, Func<Task> reconnect)
    {
        _controller = controller; _conn = conn; _dialogs = dialogs; _servers = servers; _getPins = getPins; _setPins = setPins; _toast = toast; _log = log; _post = post; _reconnect = reconnect;
        foreach (var spec in SlotCatalog.BuiltIn) Rows.Add(new ServiceRow(this, spec));
        _conn.SlotsChanged += () => _post(Refresh); _conn.StateChanged += _ => _post(Refresh);
        Refresh();
    }

    /// The server list; empty while the main window is still being built (the list is made after this page, and a saved pin used to crash every start on null, 0.9.2-0.9.9).
    IReadOnlyList<ServerItem> Servers => _servers() ?? Array.Empty<ServerItem>();
    string NameOf(string id) => Servers.FirstOrDefault(s => s.StoredId == id)?.Name is { Length: > 0 } n ? n : id;
    string CountryOf(string? id) => id is null ? Servers.FirstOrDefault(s => s.IsCurrent)?.Country ?? "" : Servers.FirstOrDefault(s => s.StoredId == id)?.Country ?? "";

    /// Reads the ticks from the active config and the servers from the pins and the running slots.
    public void Refresh()
    {
        _refreshing = true;
        try
        {
            var on = _controller.Enabled(); var pins = _getPins();
            foreach (var row in Rows)
            {
                row.Show(on.Contains(row.Id));
                row.Pinned = pins.ContainsKey(row.Id) && pins[row.Id].Length > 0;
                row.ServerText = row.Pinned ? "Закреплён: " + NameOf(pins[row.Id]) : "Сервер: Авто"; row.ServerCountry = row.Pinned ? CountryOf(pins[row.Id]) : "";
                var now = _conn.Slots?.ServerOf(row.Id);
                row.NowText = _conn.Slots is null || !_conn.Slots.ActiveSlots.Contains(row.Id) ? "" : now is null ? "сейчас: основной сервер" : "сейчас: " + NameOf(now); row.NowCountry = row.NowText.Length == 0 ? "" : CountryOf(now);
            }
        }
        finally { _refreshing = false; }
    }

    internal async void Toggled(ServiceRow row, bool on)
    {
        if (_refreshing) return;
        var ticked = Rows.Where(r => r.Enabled).Select(r => r.Id).ToList();
        var error = _controller.SetEnabled(ticked);
        if (error.Length > 0) { _toast("Не удалось изменить сервисы: " + error); _post(Refresh); return; }
        _toast(on ? $"«{row.Title}» идёт через отдельный сервер" : $"«{row.Title}» снова идёт через основной");
        Refresh();
    }

    /// The picker of [row] with the servers that can carry it, fastest first (also used by the screenshot run, so its picture is the real list).
    public ServicePickVM BuildPick(ServiceRow row)
    {
        var vm = new ServicePickVM { Hint = $"{row.Covers}: этот трафик пойдёт через сервер, который вы выберете здесь, всё остальное — через основной. Сверху самые быстрые по пингу, зелёная точка — ваш основной сервер сейчас. Закреплённый сервер работает, пока отвечает; кнопка «Авто» на странице «Сервисы» вернёт автоматический выбор. WireGuard и AmneziaWG для сервисов пока не подходят." };
        var current = _getPins().GetValueOrDefault(row.Id) ?? "";
        foreach (var s in Servers.Where(x => x.SlotCapable).OrderBy(x => x.Ping <= 0 ? int.MaxValue : x.Ping))
            vm.Items.Add(new PickItem { Id = s.StoredId, Name = s.Name, Group = s.Group, Proto = s.Proto, PingText = s.PingText, SpeedText = s.SpeedText, Country = s.Country, Core = s.Core, PingKind = s.PingKind, SpeedKind = s.SpeedKind, IsMain = s.IsCurrent, IsPinned = s.StoredId == current });
        vm.Selected = vm.Items.FirstOrDefault(i => i.Id == current);
        return vm;
    }

    internal async void Pick(ServiceRow row)
    {
        if (_dialogs() is not { } dialogs) return;
        var vm = BuildPick(row);
        if (!await dialogs.Edit($"Сервер для «{row.Title}»", vm, "Закрепить") || vm.Selected is null) return;
        await Pin(row, vm.Selected.Id);
    }

    internal async void Unpin(ServiceRow row) => await Pin(row, "");

    async Task Pin(ServiceRow row, string nodeId)
    {
        var pins = new Dictionary<string, string>(_getPins()); if (nodeId.Length > 0) pins[row.Id] = nodeId; else pins.Remove(row.Id);
        _setPins(pins); Refresh();
        SlotPinOutcome outcome;
        try { outcome = await _controller.ApplyPinAsync(row.Id, nodeId, pins); }
        catch (Exception e) when (e is Kvn.Cores.SessionException or InvalidOperationException or IOException) { _log("WARN", "slots", $"[slots] {row.Id}: не удалось переместить: {e.Message}"); return; }
        _toast(nodeId.Length > 0 ? $"«{row.Title}»: закреплён {NameOf(nodeId)}" : $"«{row.Title}»: сервер выбирается сам");
        if (outcome == SlotPinOutcome.NeedsReconnect && _conn.State == LinkState.On) { _toast("Этому серверу нужен перезапуск соединения"); await _reconnect(); }
        Refresh();
    }
}
