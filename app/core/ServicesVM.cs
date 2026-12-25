using System.Collections.ObjectModel;
using Kvn.Services;
using Kvn.Slots;
namespace Kvn.Core;

/// One service of the page «Сервисы»: a switch, how it goes (main server, a server of its own, past the tunnel), which server it uses and a way to pin one.
public sealed class ServiceRow : Obs
{
    readonly ServicesVM _owner; ServiceMode _mode; string _server = "Сервер: Авто", _now = "";
    public ServiceRow(ServicesVM owner, SlotSpec spec)
    {
        _owner = owner; Spec = spec; PickCmd = new Cmd(() => _owner.Pick(this)); AutoCmd = new Cmd(() => _owner.Unpin(this)); LaunchCmd = new Cmd(() => _owner.Launch(this)); RemoveCmd = new Cmd(() => _owner.RemoveApp(this));
    }
    public SlotSpec Spec { get; }
    public string Id => Spec.Id;
    public string Title => Spec.Title;
    public string Covers => Spec.Covers;
    public string Note => Spec.Note;
    public bool HasNote => Spec.Note.Length > 0;
    public ServiceMode Mode => _mode;
    /// The switch: on = the service's own way (`Spec.DefaultMode`), off = the service is not touched.
    public bool Enabled { get => _mode != ServiceMode.Off; set { if (Enabled == value) return; SetMode(value ? Spec.DefaultMode : ServiceMode.Off); } }
    public bool IsMain { get => _mode == ServiceMode.Main; set { if (value) SetMode(ServiceMode.Main); } }
    public bool IsOwn { get => _mode == ServiceMode.Own; set { if (value) SetMode(ServiceMode.Own); } }
    public bool IsDirect { get => _mode == ServiceMode.Direct; set { if (value) SetMode(ServiceMode.Direct); } }
    void SetMode(ServiceMode mode) { if (_mode == mode) return; _mode = mode; RaiseMode(); _owner.Toggled(this, mode); }
    void RaiseMode() => Raise(nameof(Enabled), nameof(IsMain), nameof(IsOwn), nameof(IsDirect), nameof(PickVisible), nameof(Mode), nameof(ModeText));
    /// Sets the mode without writing anything (the page is refreshing from the config).
    public void Show(ServiceMode mode) { if (_mode == mode) return; _mode = mode; RaiseMode(); }
    public bool PickVisible => _mode == ServiceMode.Own;
    public string ModeText => _mode switch { ServiceMode.Main => "через основной сервер", ServiceMode.Own => "через свой сервер", ServiceMode.Direct => "напрямую, мимо VPN", _ => "" };
    public string ServerText { get => _server; set => Set(ref _server, value); }
    /// Country codes of the pinned server and of the one carrying the service now (their flags stand before the names; owner 2026-12-11 «flags must be everywhere»).
    string _serverCc = "", _nowCc = "";
    public string ServerCountry { get => _serverCc; set { if (Set(ref _serverCc, value)) Raise(nameof(HasServerFlag)); } } public bool HasServerFlag => _serverCc.Length > 0;
    public string NowCountry { get => _nowCc; set { if (Set(ref _nowCc, value)) Raise(nameof(HasNowFlag)); } } public bool HasNowFlag => _nowCc.Length > 0 && HasNow;
    /// While connected: which server carries the service right now.
    public string NowText { get => _now; set { if (Set(ref _now, value)) Raise(nameof(HasNow), nameof(HasNowFlag)); } }
    public bool HasNow => _now.Length > 0;
    bool _pinned; public bool Pinned { get => _pinned; set => Set(ref _pinned, value); }
    /// «Авто» of this service picks only from this country (owner 2026-12-18); "" = any country. The choices are the countries of the servers that can carry a service.
    public ObservableCollection<CountryOption> Countries { get; } = new();
    CountryOption? _country;
    public CountryOption? Country { get => _country; set { if (value is null || ReferenceEquals(_country, value)) return; var changed = _country is not null && _country.Code != value.Code; _country = value; Raise(); if (changed && !_owner.Refreshing) _owner.CountryChosen(this, value.Code); } }
    public void ShowCountry(CountryOption option) { if (ReferenceEquals(_country, option)) return; _country = option; Raise(nameof(Country)); }
    /// The service has a desktop program that may ignore the Windows proxy (the agents of ChatGPT and Codex, Claude Code, Cursor): the button starts it through the tunnel.
    public bool CanLaunch => ServicesVM.Launchable.Contains(Spec.Id);
    public Cmd PickCmd { get; }
    public Cmd AutoCmd { get; }
    public Cmd LaunchCmd { get; }
    /// A program the person added: the row can be removed.
    public bool IsOwnApp => Spec.Id.StartsWith(OwnApps.Prefix, StringComparison.Ordinal);
    public Cmd RemoveCmd { get; }
}

/// A country in the country picker of a service.
public sealed class CountryOption
{
    public string Code { get; init; } = ""; public string Title { get; init; } = "";
    public bool HasFlag => Code.Length == 2;
    public override string ToString() => Title;
}

/// A heading of the page «Сервисы» with its services.
public sealed class ServiceGroup
{
    public string Title { get; init; } = "";
    public ObservableCollection<ServiceRow> Rows { get; } = new();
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

/// A program in the picker «Добавить приложение».
public sealed record AppChoice(string Title, string Exe, string Path);

/// The picker of a program: the running ones, or a file.
public sealed class AppPickVM : Obs
{
    AppChoice? _sel; IReadOnlyList<AppChoice> _items = Array.Empty<AppChoice>();
    public string Hint => "Весь трафик этой программы пойдёт через сервер, который вы выберете следующим шагом. Программы, которые не смотрят на прокси Windows, так работают только в режиме TUN.";
    public IReadOnlyList<AppChoice> Items { get => _items; set { if (Set(ref _items, value)) Raise(nameof(IsEmpty)); } }
    public bool IsEmpty => _items.Count == 0;
    public AppChoice? Selected { get => _sel; set => Set(ref _sel, value); }
    public Cmd BrowseCmd { get; init; } = new(() => { });
}

/// The page «Сервисы» (port of `ui/services_page.py`; docs/SERVICE_SLOTS.md): ready-made settings for services and programs (owner 2026-12-18: «готовые шаблоны приложений», «разные сервера для разных ИИ»).
/// A service goes through the main server, a server of its own («Авто» picks the best free one, a pinned server wins while it is good) or past the tunnel. Every choice is WRITTEN into the active sing-box JSON
/// (visible and editable on the routing pages, owner 2026-11-16).
public sealed class ServicesVM : Obs
{
    /// The services whose desktop programs may ignore the Windows proxy and can be started through the tunnel from the page.
    public static readonly HashSet<string> Launchable = new() { SlotCatalog.OpenAi, SlotCatalog.Anthropic, SlotCatalog.OtherAi };
    /// Where these programs usually live when they are not running (the person can choose another file once).
    static readonly Dictionary<string, string[]> KnownPaths = new()
    {
        [SlotCatalog.Anthropic] = new[] { @"%LOCALAPPDATA%\AnthropicClaude\claude.exe" },
        [SlotCatalog.OtherAi] = new[] { @"%LOCALAPPDATA%\Programs\cursor\Cursor.exe" },
    };

    readonly SlotController _controller; readonly ConnectionService _conn; readonly Func<IDialogs?> _dialogs; readonly Func<IReadOnlyList<ServerItem>> _servers; readonly Func<Dictionary<string, string>> _getPins; readonly Action<Dictionary<string, string>> _setPins;
    readonly Action<string> _toast; readonly Action<string, string, string> _log; readonly Action<Action> _post; readonly Func<Task> _reconnect; bool _refreshing;
    public ObservableCollection<ServiceRow> Rows { get; } = new();
    public ObservableCollection<ServiceGroup> Groups { get; } = new();
    /// The launch paths the person chose (settings) and the system file picker for an .exe (null when the window has none).
    public Func<Dictionary<string, string>> GetLaunchPaths { get; set; } = () => new();
    public Action<Dictionary<string, string>> SetLaunchPaths { get; set; } = _ => { };
    public Func<Task<string?>>? PickExe { get; set; }
    public Func<Dictionary<string, string>> GetCountries { get; set; } = () => new();
    public Action<Dictionary<string, string>> SetCountries { get; set; } = _ => { };
    internal bool Refreshing => _refreshing;
    public Cmd AddAppCmd { get; }
    public Cmd TerminalCmd { get; }

    public ServicesVM(SlotController controller, ConnectionService conn, Func<IDialogs?> dialogs, Func<IReadOnlyList<ServerItem>> servers, Func<Dictionary<string, string>> getPins, Action<Dictionary<string, string>> setPins, Action<string> toast, Action<string, string, string> log, Action<Action> post, Func<Task> reconnect)
    {
        _controller = controller; _conn = conn; _dialogs = dialogs; _servers = servers; _getPins = getPins; _setPins = setPins; _toast = toast; _log = log; _post = post; _reconnect = reconnect;
        TerminalCmd = new Cmd(OpenTerminal); AddAppCmd = Cmd.Async(AddAppAsync);
        try { _controller.MigrateLegacyAi(_getPins, _setPins); } catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { _log("WARN", "slots", "[slots] the AI service was not split: " + e.Message); }
        foreach (var spec in SlotCatalog.BuiltIn)
        {
            var row = new ServiceRow(this, spec); Rows.Add(row);
            var group = Groups.FirstOrDefault(g => g.Title == spec.Group); if (group is null) Groups.Add(group = new ServiceGroup { Title = spec.Group }); group.Rows.Add(row);
        }
        _conn.SlotsChanged += () => _post(Refresh); _conn.StateChanged += _ => _post(Refresh);
        Refresh();
    }

    // ---- the person's own programs ----
    Func<List<OwnApp>> _getApps = () => new(); Action<List<OwnApp>> _setApps = _ => { };
    /// Called once the settings are there: the saved programs become rows, first on the page.
    public void LoadOwnApps(Func<List<OwnApp>> get, Action<List<OwnApp>> set)
    {
        _getApps = get; _setApps = set; _controller.Catalog = () => OwnApps.Catalog(_getApps());
        foreach (var app in get()) ShowApp(app); Refresh();
    }
    ServiceRow ShowApp(OwnApp app)
    {
        var row = new ServiceRow(this, OwnApps.SpecOf(app)); Rows.Add(row); var group = Groups.FirstOrDefault(g => g.Title == OwnApps.Group);
        if (group is null) Groups.Insert(0, group = new ServiceGroup { Title = OwnApps.Group }); group.Rows.Add(row); return row;
    }

    /// The running programs with a file of their own, one line a program; system processes and this app are left out.
    static IReadOnlyList<AppChoice> RunningApps(IReadOnlyCollection<OwnApp> have)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows); var found = new Dictionary<string, AppChoice>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
            using (p)
                try
                {
                    if (p.MainModule?.FileName is not { Length: > 0 } path || windows.Length > 0 && path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue; var exe = Path.GetFileName(path);
                    if (found.ContainsKey(exe) || OwnApps.Obstacle(exe, have).Length > 0) continue; found[exe] = ChoiceOf(path);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }   // a protected process, or it has just ended
        return found.Values.OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    static AppChoice ChoiceOf(string path)
    {
        var exe = Path.GetFileName(path); string title; try { title = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { title = ""; }
        return new(title.Length is > 0 and <= 60 ? title : Path.GetFileNameWithoutExtension(exe), exe, path);
    }

    async Task AddAppAsync()
    {
        if (_dialogs() is not { } dialogs) return; AppPickVM vm = null!;
        vm = new AppPickVM { BrowseCmd = Cmd.Async(async () => { if (PickExe is null || await PickExe() is not { Length: > 0 } path) return; var chosen = ChoiceOf(path); vm.Items = vm.Items.Where(i => !i.Exe.Equals(chosen.Exe, StringComparison.OrdinalIgnoreCase)).Prepend(chosen).ToList(); vm.Selected = chosen; }) };
        var have = _getApps().ToList(); _ = Task.Run(() => RunningApps(have)).ContinueWith(t => _post(() => { if (vm.Items.Count == 0) vm.Items = t.Result; else vm.Items = vm.Items.Concat(t.Result.Where(r => vm.Items.All(i => i.Exe != r.Exe))).ToList(); }), TaskContinuationOptions.OnlyOnRanToCompletion);
        if (!await dialogs.Edit("Приложение через свой сервер", vm, "Дальше") || vm.Selected is not { } app) return;
        if (AddApp(app.Title, app.Exe) is { } row) Pick(row);
    }

    /// Adds the program and turns it on (a server of its own, «Авто» until the person picks one); null = refused, the reason was said.
    public ServiceRow? AddApp(string title, string exe)
    {
        var apps = _getApps(); if (OwnApps.Obstacle(exe, apps) is { Length: > 0 } why) { _toast(why); return null; }
        var app = new OwnApp(OwnApps.IdOf(exe), title, exe); _setApps(apps.Append(app).ToList()); var row = ShowApp(app); Refresh(); row.IsOwn = true; _log("INFO", "slots", $"[slots] a program was added: {app.Id}"); return row;
    }

    internal void RemoveApp(ServiceRow row)
    {
        if (!row.IsOwnApp) return; row.Enabled = false; if (row.Enabled) return;   // the config was not written: the reason was said, the row stays
        _setApps(_getApps().Where(a => a.Id != row.Id).ToList()); Rows.Remove(row); if (Groups.FirstOrDefault(g => g.Title == OwnApps.Group) is { } group) { group.Rows.Remove(row); if (group.Rows.Count == 0) Groups.Remove(group); }
        var pins = new Dictionary<string, string>(_getPins()); if (pins.Remove(row.Id)) _setPins(pins); var countries = new Dictionary<string, string>(GetCountries()); if (countries.Remove(row.Id)) SetCountries(countries); _toast($"«{row.Title}» убрано");
    }

    /// The server list; empty while the main window is still being built (the list is made after this page, and a saved pin used to crash every start on null, 0.9.2-0.9.9).
    IReadOnlyList<ServerItem> Servers => _servers() ?? Array.Empty<ServerItem>();
    string NameOf(string id) => Servers.FirstOrDefault(s => s.StoredId == id)?.Name is { Length: > 0 } n ? n : id;
    string CountryOf(string? id) => id is null ? Servers.FirstOrDefault(s => s.IsCurrent)?.Country ?? "" : Servers.FirstOrDefault(s => s.StoredId == id)?.Country ?? "";
    /// A proxy-mode tunnel is up: the programs started from the page get its port.
    public bool ProxyUp => _conn.State == LinkState.On && _conn.Mode == TunnelMode.Proxy && _conn.UserHttpPort > 0;

    /// Reads the modes from the active config and the servers from the pins and the running slots.
    public void Refresh()
    {
        _refreshing = true;
        try
        {
            var modes = _controller.Modes(); var pins = _getPins(); var countries = GetCountries();
            var codes = Servers.Where(x => x.SlotCapable && x.Country.Length == 2).Select(x => x.Country.ToUpperInvariant()).Distinct().OrderBy(c => Kvn.Services.Servers.CountryNames.Title(c), StringComparer.CurrentCulture).ToList();
            foreach (var row in Rows)
            {
                row.Show(modes.GetValueOrDefault(row.Id, ServiceMode.Off));
                row.Pinned = pins.ContainsKey(row.Id) && pins[row.Id].Length > 0;
                var want = countries.GetValueOrDefault(row.Id, "").ToUpperInvariant(); var list = want.Length > 0 && !codes.Contains(want) ? codes.Append(want).ToList() : codes;
                if (row.Countries.Count != list.Count + 1 || !row.Countries.Skip(1).Select(c => c.Code).SequenceEqual(list))
                { row.Countries.Clear(); row.Countries.Add(new CountryOption { Code = "", Title = "Любая страна" }); foreach (var c in list) row.Countries.Add(new CountryOption { Code = c, Title = Kvn.Services.Servers.CountryNames.Title(c) }); }
                row.ShowCountry(row.Countries.FirstOrDefault(c => c.Code == want) ?? row.Countries[0]);
                row.ServerText = row.Pinned ? "Закреплён: " + NameOf(pins[row.Id]) : "Сервер: Авто"; row.ServerCountry = row.Pinned ? CountryOf(pins[row.Id]) : "";
                var now = _conn.Slots?.ServerOf(row.Id);
                row.NowText = _conn.Slots is null || !_conn.Slots.ActiveSlots.Contains(row.Id) ? "" : now is null ? "сейчас: основной сервер" : "сейчас: " + NameOf(now); row.NowCountry = row.NowText.Length == 0 ? "" : CountryOf(now);
            }
            Raise(nameof(ProxyUp));
        }
        finally { _refreshing = false; }
    }

    internal void Toggled(ServiceRow row, ServiceMode mode)
    {
        if (_refreshing) return;
        var modes = Rows.Where(r => r.Mode != ServiceMode.Off).ToDictionary(r => r.Id, r => r.Mode);
        var error = _controller.SetModes(modes);
        if (error.Length > 0) { _toast("Не удалось изменить сервисы: " + error); _post(Refresh); return; }
        _toast(mode == ServiceMode.Off ? $"«{row.Title}» идёт как обычно" : $"«{row.Title}» идёт {row.ModeText}");
        Refresh();
    }

    /// A country was chosen for a service: saved, and a running slot on «Авто» moves to the best server of that country when it can without a restart.
    internal async void CountryChosen(ServiceRow row, string code)
    {
        var all = new Dictionary<string, string>(GetCountries()); if (code.Length > 0) all[row.Id] = code; else all.Remove(row.Id); SetCountries(all);
        _toast(code.Length > 0 ? $"«{row.Title}»: «Авто» выбирает сервер только из страны «{Kvn.Services.Servers.CountryNames.Title(code)}»" : $"«{row.Title}»: «Авто» выбирает из всех стран");
        var pins = _getPins(); if (pins.TryGetValue(row.Id, out var pin) && pin.Length > 0) return;   // a pinned server stays
        try { var outcome = await _controller.ApplyPinAsync(row.Id, "", pins); if (outcome == SlotPinOutcome.NeedsReconnect && _conn.State == LinkState.On) await _reconnect(); }
        catch (Exception e) when (e is Kvn.Cores.SessionException or InvalidOperationException or IOException) { _log("WARN", "slots", $"[slots] {row.Id}: не удалось переместить: {e.Message}"); }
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

    /// «Запустить через VPN»: the program of the service starts as the person with the proxy variables of this tunnel, so its agents that ignore the Windows proxy (codex.exe of ChatGPT and Codex) go through
    /// the tunnel too. A running copy is closed first (it would only bring its old window forward). A Store app cannot be started from its file: it is closed and the person opens it again from the Start menu,
    /// where it gets the proxy variables of the connection.
    internal async void Launch(ServiceRow row)
    {
        if (_conn.State == LinkState.On && _conn.Mode == TunnelMode.Tun) { _toast($"В режиме TUN «{row.Title}» и так идёт через туннель: запустите программу как обычно"); return; }
        if (!ProxyUp) { _toast("Сначала подключитесь: программа получит адрес туннеля"); return; }
        var running = UnelevatedLauncher.Running(row.Spec.ProcessNames);
        var paths = GetLaunchPaths(); var path = running.Select(r => r.Path).FirstOrDefault(p => !p.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            ?? running.Select(r => r.Path).FirstOrDefault()
            ?? (paths.TryGetValue(row.Id, out var saved) && File.Exists(saved) ? saved : null)
            ?? KnownPaths.GetValueOrDefault(row.Id)?.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
        if (path is null)
        {
            if (PickExe is null) { _toast("Программа не найдена: запустите её один раз, и кнопка её запомнит"); return; }
            _toast($"Укажите файл программы «{row.Title}» (.exe)"); path = await PickExe(); if (string.IsNullOrEmpty(path)) return;
        }
        bool store = path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
        if (running.Count > 0)
        {
            if (_dialogs() is not { } dialogs || !await dialogs.Confirm($"Перезапустить «{row.Title}»?", "Программа уже запущена без туннеля. Она закроется" + (store ? ", а потом откройте её снова из меню «Пуск»: программа из Microsoft Store запускается только оттуда" : " и сразу откроется снова через VPN") + ". Несохранённое в ней может пропасть.", "Перезапустить")) return;
            foreach (var (pid, _) in running) try { using var p = System.Diagnostics.Process.GetProcessById(pid); p.Kill(entireProcessTree: true); p.WaitForExit(5000); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        if (store)
        {
            _toast(_conn.ProxyEnvEnabled ? $"Откройте «{row.Title}» из меню «Пуск»: переменные прокси уже включены, программа пойдёт через VPN" : "Включите «Переменные прокси для программ» на главной и откройте программу из меню «Пуск»");
            return;
        }
        try
        {
            var env = EnvProxyPlan.ForChild("127.0.0.1", _conn.UserHttpPort, PrivateNames.NoProxy(PrivateNames.Domains(PrivateNames.ReadWindows())));
            await Task.Run(() => UnelevatedLauncher.Start(path, "", env));
            if (!paths.TryGetValue(row.Id, out var known) || known != path) { var updated = new Dictionary<string, string>(paths) { [row.Id] = path }; SetLaunchPaths(updated); }
            _log("INFO", "slots", $"[slots] {row.Id}: {Path.GetFileName(path)} запущен через туннель (HTTPS_PROXY=http://127.0.0.1:{_conn.UserHttpPort})");
            _toast($"«{row.Title}» запущен через VPN");
        }
        catch (System.ComponentModel.Win32Exception e) { _log("WARN", "slots", $"[slots] {row.Id}: не запустился: {e.Message}"); _toast($"«{row.Title}» не запустился: {e.Message}"); }
    }

    /// «Терминал через VPN»: PowerShell as the person with the proxy variables of this tunnel, for Codex CLI, Claude Code, Gemini CLI and anything else started from it.
    void OpenTerminal()
    {
        if (!ProxyUp) { _toast(_conn.State == LinkState.On ? "В режиме TUN любой терминал и так идёт через туннель" : "Сначала подключитесь: терминал получит адрес туннеля"); return; }
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"); int port = _conn.UserHttpPort;
        try
        {
            UnelevatedLauncher.Start(shell, $"-NoExit -NoLogo -Command \"Write-Host 'Zapret KVN: программы из этого окна идут через VPN (HTTPS_PROXY=http://127.0.0.1:{port}). Например: codex, claude, gemini' -ForegroundColor Green\"", EnvProxyPlan.ForChild("127.0.0.1", port, PrivateNames.NoProxy(PrivateNames.Domains(PrivateNames.ReadWindows()))), newConsole: true);
            _log("INFO", "slots", $"[slots] terminal through the tunnel opened (HTTPS_PROXY=http://127.0.0.1:{port})");
        }
        catch (System.ComponentModel.Win32Exception e) { _toast("Терминал не открылся: " + e.Message); }
    }
}
