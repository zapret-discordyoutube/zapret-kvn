using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
namespace Kvn.Core;

public enum ConnState { Off, Connecting, On, Stopping }

public sealed class MainVM : Obs
{
    readonly Action<Action> _post; readonly Random _r = new(11); readonly Timer _timer;
    readonly string _cfgPath; DateTime _since; int _tick;
    public IDialogs? Dialogs { get; set; }
    public event Action? SeriesChanged;
    public event Action<string>? Notify;           // tray balloon / toast text
    public event Action<string>? CopyRequested;
    public event Action<string>? Navigate;
    public Cmd GoCmd => new(p => Navigate?.Invoke((string)p!));

    readonly bool _persist; public TrafficStats Stats { get; }
    /// Data folder: KVN_SPIKE_DATA (tests) > "data" next to ZapretKVN.exe (portable build) > %APPDATA%\KvnSpike.
    public static string DataDir
    {
        get
        {
            if (Environment.GetEnvironmentVariable("KVN_SPIKE_DATA") is { Length: > 0 } d) return d;
            var root = Directory.GetParent(AppContext.BaseDirectory.TrimEnd('\\', '/'))?.FullName;
            if (root != null && Directory.Exists(Path.Combine(root, "data"))) return Path.Combine(root, "data");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KvnSpike");
        }
    }
    public MainVM(Action<Action> post, bool persist = true)
    {
        _post = post; _persist = persist; Stats = new TrafficStats(DataDir, persist);
        _cfgPath = Path.Combine(DataDir, "settings.json");
        Cfg = LoadSettings();
        Cfg.PropertyChanged += (_, e) => { SaveSettings(); if (e.PropertyName == nameof(Settings.GroupMode)) Rebuild(); };
        All = Sample.Servers(); Subs = new(Sample.Subs()); Rules = new(Sample.Rules()); Presets = new(Sample.Presets());
        Services = new(Sample.Services()); HistoryAll = Sample.History(); Procs = Sample.Procs(); Clients = new(Sample.Clients()); Cores = new(Sample.Cores());
        foreach (var r in Rules) r.PropertyChanged += (_, _) => Raise(nameof(RuleJson));
        for (int i = 0; i < 400; i++) All[_r.Next(All.Count)].Ping = _r.Next(24, 420);
        CurrentServer = All.First(s => s.Proto == "VLESS Reality" && s.Ping > 0); CurrentServer.IsCurrent = false;
        ConnectCmd = Cmd.Async(ToggleConnect, e => ShowToast("Ошибка: " + e.Message));
        TestAllCmd = Cmd.Async(TestAll); CancelTestCmd = new Cmd(() => _testCts?.Cancel());
        ConnectSelectedCmd = Cmd.Async(async () => { if (Selected == null) return; if (State == ConnState.On) await Disconnect(); CurrentServer = Selected; await Connect(); });
        PingSelectedCmd = Cmd.Async(async () => { if (Selected == null) return; var s = Selected; s.Ping = 0; await Task.Delay(350); s.Ping = _r.Next(22, 380); ShowToast($"{s.Name}: {s.PingText}"); RefreshTop(); });
        FavoriteCmd = new Cmd(() => { if (Selected != null) { Selected.Favorite = !Selected.Favorite; Rebuild(); } });
        DeleteCmd = new Cmd(() =>
        {
            if (Selected == null) return; var s = Selected; int at = All.IndexOf(s);
            All.Remove(s); Selected = null; SelectedRow = null; Rebuild();
            ShowToast($"Сервер «{s.Name}» удалён", "Отменить", () => { All.Insert(Math.Min(at, All.Count), s); Rebuild(); });
        });
        EditCmd = Cmd.Async(async () =>
        {
            if (Selected == null) return; var s = Selected;
            var vm = new AddServerVM { Name = s.Name, Address = s.Address, Sni = s.Sni, ProtoIndex = Math.Max(0, Array.IndexOf(AddServerVM.Protos, s.Proto)) }; vm.PortText = s.Port.ToString();
            if (!await Dialogs!.Edit("Изменить сервер", vm, "Сохранить")) return;
            s.Name = vm.Name; s.Address = vm.Address; s.Sni = vm.Sni; s.Port = vm.Port; s.Proto = AddServerVM.Protos[vm.ProtoIndex]; s.Touch(); Raise(nameof(Selected)); Rebuild(); ShowToast("Сохранено");
        });
        AddServerCmd = Cmd.Async(async () =>
        {
            var vm = new AddServerVM(); if (!await Dialogs!.Edit("Добавить сервер", vm, "Добавить") || !vm.Valid) return;
            var s = new ServerItem { Id = All.Count + 1, Name = string.IsNullOrWhiteSpace(vm.Name) ? vm.Address : vm.Name, Country = "—", City = "вручную", Group = "Свои", Proto = AddServerVM.Protos[vm.ProtoIndex], Address = vm.Address, Port = vm.Port, Sni = vm.Sni, Uuid = Guid.NewGuid().ToString() };
            All.Insert(0, s); Rebuild(); ShowToast("Сервер добавлен в группу «Свои»");
        });
        CopyLinkCmd = new Cmd(() => { if (Selected != null) { CopyRequested?.Invoke(Selected.Link); ShowToast("Ссылка скопирована"); } });
        ImportCmd = Cmd.Async(async () => { var vm = new AddServerVM(); if (await Dialogs!.Edit("Импорт из ссылки", vm, "Импортировать") && vm.Valid) ShowToast("Импортирован 1 сервер"); });
        ExpandAllCmd = new Cmd(() => { _collapsed.Clear(); Rebuild(); }); CollapseAllCmd = new Cmd(() => { foreach (var g in All.Select(GroupKey).Distinct()) _collapsed.Add(g); Rebuild(); });
        // subscriptions
        AddSubCmd = Cmd.Async(async () => { var vm = new SubVM(); if (!await Dialogs!.Edit("Добавить подписку", vm, "Добавить") || string.IsNullOrWhiteSpace(vm.Name)) return; Subs.Add(new SubscriptionItem { Name = vm.Name, Url = vm.Url, Nodes = 0, Traffic = "—", Expires = "—", Updated = "не обновлялась" }); ShowToast("Подписка добавлена"); });
        RemoveSubCmd = new Cmd(() =>
        {
            if (SelectedSub == null) return; var s = SelectedSub; int at = Subs.IndexOf(s); Subs.Remove(s);
            ShowToast($"Подписка «{s.Name}» удалена", "Отменить", () => Subs.Insert(Math.Min(at, Subs.Count), s));
        });
        UpdateAllCmd = Cmd.Async(UpdateAllSubs); UpdateSubCmd = Cmd.Async(async () => { if (SelectedSub == null) return; await UpdateSub(SelectedSub); });
        // routing
        AddRuleCmd = Cmd.Async(async () => { var vm = new RuleVM(); if (!await Dialogs!.Edit("Новое правило", vm, "Добавить") || string.IsNullOrWhiteSpace(vm.Match)) return; var r = new RuleItem { Kind = RuleVM.Kinds[vm.KindIndex], Match = vm.Match, Action = RuleVM.Actions[vm.ActionIndex] }; r.PropertyChanged += (_, _) => Raise(nameof(RuleJson)); Rules.Insert(0, r); SelectedRule = r; Raise(nameof(RuleJson)); });
        RemoveRuleCmd = new Cmd(() =>
        {
            if (SelectedRule == null) return; var r = SelectedRule; int at = Rules.IndexOf(r); Rules.Remove(r); Raise(nameof(RuleJson));
            ShowToast($"Правило «{r.Match}» удалено", "Отменить", () => { Rules.Insert(Math.Min(at, Rules.Count), r); Raise(nameof(RuleJson)); });
        });
        RuleUpCmd = new Cmd(() => MoveRule(-1)); RuleDownCmd = new Cmd(() => MoveRule(1));
        ApplyRoutingCmd = Cmd.Async(async () => { ShowToast("Применяю маршруты…"); Log("INFO", "route", $"Правил: {Rules.Count(r => r.Enabled)}, перезагрузка конфигурации sing-box"); await Task.Delay(700); ShowToast("Маршрутизация применена"); });
        // zapret
        TogglePresetCmd = Cmd.Async(async () => { var p = SelectedPreset; if (p == null) return; if (!p.Running) foreach (var o in Presets) o.Running = false; await Task.Delay(500); p.Running = !p.Running; Log("INFO", "zapret", p.Running ? $"Пресет «{p.Name}» запущен ({p.Engine})" : "winws2 остановлен, WinDivert выгружен"); ShowToast(p.Running ? "Обход включён" : "Обход выключен"); });
        TunePresetCmd = Cmd.Async(async () => { var p = SelectedPreset; if (p == null) return; var vm = new TuneVM { Preset = p.Name }; if (await Dialogs!.Edit("Настройка пресета", vm, "Сохранить")) ShowToast("Параметры пресета сохранены"); });
        ImportPresetCmd = new Cmd(() => ShowToast("Импорт пресета: выберите файл .cmd или .txt"));
        // services
        PinCmd = Cmd.Async(async () => { var s = SelectedService; if (s == null) return; var vm = new PickServerVM(All); if (await Dialogs!.Edit($"Сервер для «{s.Title}»", vm, "Закрепить") && vm.Selected != null) { s.Pinned = vm.Selected; ShowToast($"{s.Title} → {vm.Selected.Name}"); } });
        UnpinCmd = new Cmd(() => { if (SelectedService != null) SelectedService.Pinned = null; });
        // logs
        ClearLogCmd = new Cmd(() => { _logs.Clear(); RefreshLogs(); }); SaveLogCmd = new Cmd(() => ShowToast("Журнал сохранён в Загрузки"));
        // updates
        CheckUpdatesCmd = Cmd.Async(CheckUpdates); InstallUpdateCmd = Cmd.Async(InstallUpdate); UpdateCoreCmd = Cmd.Async(async () => { if (SelectedCore != null) await UpdateCore(SelectedCore); });
        ClearClientsCmd = new Cmd(() => Clients.Clear());
        ResetCmd = Cmd.Async(async () => { if (await Dialogs!.Confirm("Сбросить настройки?", "Все параметры вернутся к значениям по умолчанию.", "Сбросить")) { var d = new Settings(); foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite)) p.SetValue(Cfg, p.GetValue(d)); ShowToast("Настройки сброшены"); } });
        DiagCmd = Cmd.Async(async () => { ShowToast("Собираю диагностику…"); await Task.Delay(900); ShowToast("Архив сохранён: zapret-kvn-diagnostics.zip"); });
        SelectedPreset = Presets[0]; SelectedSub = Subs[0]; SelectedService = Services[0]; SelectedRule = Rules[0]; SelectedCore = Cores[0];
        Rebuild(); RefreshLogs(); RefreshHistory(); RefreshTop();
        for (int i = 0; i < 6; i++) Log("INFO", i % 2 == 0 ? "app" : "core", new[] { "Приложение запущено, v0.8.138", "Профиль загружен: 2000 серверов", "Проверка подписок: 3 из 3 актуальны", "Родные ядра найдены: Xray, sing-box, Hysteria, Amnezia, Naive", "WinDivert выгружен, помощники остановлены", "Готово к подключению" }[i]);
        _timer = new Timer(_ => _post(Tick), null, 1000, 1000);
    }

    // ---------- settings ----------
    public Settings Cfg { get; }
    Settings LoadSettings() { try { if (File.Exists(_cfgPath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(_cfgPath)) ?? new(); } catch { } return new(); }
    void SaveSettings() { if (!_persist) return; try { Directory.CreateDirectory(Path.GetDirectoryName(_cfgPath)!); File.WriteAllText(_cfgPath, JsonSerializer.Serialize(Cfg)); } catch { } }

    // ---------- toast ----------
    string _toast = "", _toastAct = ""; bool _toastOn; int _toastGen; Action? _toastAction;
    public string ToastText { get => _toast; private set => Set(ref _toast, value); }
    public string ToastActionText { get => _toastAct; private set { Set(ref _toastAct, value); Raise(nameof(HasToastAction)); } } public bool HasToastAction => _toastAct.Length > 0;
    public bool ToastVisible { get => _toastOn; private set => Set(ref _toastOn, value); }
    public Cmd ToastActionCmd => new(() => { var a = _toastAction; _toastAction = null; ToastVisible = false; a?.Invoke(); });
    public void ShowToast(string t, string? actionText = null, Action? action = null)
    {
        _toastAction = action; ToastActionText = actionText ?? ""; ToastText = t; ToastVisible = true; var g = ++_toastGen; Notify?.Invoke(t);
        _ = Task.Delay(actionText == null ? 3200 : 7000).ContinueWith(_ => _post(() => { if (g == _toastGen) { ToastVisible = false; _toastAction = null; } }));
    }

    // ---------- connection ----------
    ConnState _state = ConnState.Off; ServerItem? _cur; string _uptime = "00:00:00"; double _down, _up; double _totDown, _totUp; int _ping;
    public ConnState State { get => _state; private set { if (Set(ref _state, value)) Raise(nameof(StateKey), nameof(StateText), nameof(IsOn), nameof(IsOff), nameof(IsBusy), nameof(NotBusy), nameof(ButtonText), nameof(StateHint), nameof(Connecting)); } }
    public string StateKey => _state.ToString().ToLowerInvariant();
    public string StateText => _state switch { ConnState.Off => "Отключено", ConnState.Connecting => "Подключение…", ConnState.On => "Подключено", _ => "Отключение…" };
    public string StateHint => _state switch { ConnState.Off => "Нажмите на сферу, чтобы подключиться", ConnState.Connecting => "Запускаю родное ядро и поднимаю TUN", ConnState.On => $"Через {CurrentServer?.Name} · ядро {CurrentServer?.Core}", _ => "Закрываю соединения" };
    public bool IsOn => _state == ConnState.On; public bool IsOff => _state == ConnState.Off; public bool IsBusy => _state is ConnState.Connecting or ConnState.Stopping; public bool NotBusy => !IsBusy; public bool Connecting => _state == ConnState.Connecting;
    public string ButtonText => _state switch { ConnState.Off => "Подключиться", ConnState.On => "Отключиться", _ => "Подождите…" };
    public ServerItem? CurrentServer { get => _cur; set { if (Set(ref _cur, value)) Raise(nameof(CurrentCountry), nameof(CurrentName), nameof(CurrentProto), nameof(CurrentCore), nameof(StateHint)); } }
    public string CurrentCountry => _cur?.Country ?? "";
    public string CurrentName => _cur?.Name ?? "Сервер не выбран"; public string CurrentProto => _cur?.Proto ?? "—"; public string CurrentCore => _cur?.Core ?? "—";
    public string Uptime { get => _uptime; private set => Set(ref _uptime, value); }
    public string DownText => $"{_down:0.0}"; public string UpText => $"{_up:0.0}";
    public string TotalDownText => FormatBytes(_totDown); public string TotalUpText => FormatBytes(_totUp);
    public string PingNowText => _state == ConnState.On ? $"{_ping} мс" : "—";
    public double[] DownSeries { get; } = new double[90]; public double[] UpSeries { get; } = new double[90];
    public Cmd ConnectCmd { get; }
    public bool Tun { get => Cfg.Tun; set { Cfg.Tun = value; Raise(); } }
    static string FormatBytes(double mb) => mb >= 1024 ? $"{mb / 1024:0.00} ГБ" : $"{mb:0.0} МБ";

    async Task ToggleConnect() { if (_state == ConnState.Off) await Connect(); else if (_state == ConnState.On) await Disconnect(); }
    async Task Connect()
    {
        var s = CurrentServer ?? All.First(); State = ConnState.Connecting;
        Log("INFO", "core", $"Выбрано ядро {s.Core} для протокола {s.Proto}"); await Task.Delay(700);
        Log("INFO", "tun", Cfg.Tun ? "TUN-адаптер поднят (sing-box, стек " + new[] { "gvisor", "system", "mixed" }[Cfg.TunStackIndex] + ")" : "Системный прокси включён"); await Task.Delay(700);
        foreach (var o in All.Where(o => o.IsCurrent)) o.IsCurrent = false; s.IsCurrent = true; if (s.Ping <= 0) s.Ping = _r.Next(30, 120); _ping = s.Ping;
        _since = DateTime.Now; _totDown = _totUp = 0; State = ConnState.On; Raise(nameof(PingNowText));
        Log("INFO", "core", $"Подключено: {s.Name} ({s.Address}:{s.Port}), пинг {s.Ping} мс"); ShowToast("Подключено · " + s.Name);
    }
    async Task Disconnect()
    {
        State = ConnState.Stopping; await Task.Delay(600);
        var dur = DateTime.Now - _since; foreach (var o in All.Where(o => o.IsCurrent)) o.IsCurrent = false;
        HistoryAll.Insert(0, new HistoryItem { When = DateTime.Now, Date = DateTime.Now.ToString("dd.MM HH:mm"), Server = CurrentName, Mode = Cfg.Tun ? "TUN" : "Прокси", Duration = $"{(int)dur.TotalHours} ч {dur.Minutes:00} мин", Down = FormatBytes(_totDown), Up = FormatBytes(_totUp) });
        _down = _up = 0; Array.Clear(DownSeries); Array.Clear(UpSeries); SeriesChanged?.Invoke(); RaiseSpeeds();
        Stats.Save(true); State = ConnState.Off; Raise(nameof(PingNowText)); Log("INFO", "core", "Отключено, ядро остановлено"); RefreshHistory(); ShowToast("Отключено");
    }
    void RaiseSpeeds() => Raise(nameof(DownText), nameof(UpText), nameof(TotalDownText), nameof(TotalUpText));

    string[] _lines = { "Соединение tcp → {h}: через прокси", "DNS {h}: ответ 23 мс", "Маршрут {h}: правило «Прокси»", "UDP 443 → {h}: отклонено (QUIC выключен)", "Потоков: {n}, ошибок 0", "WARP-хоп: рукопожатие {n} мс" };
    string[] _hosts = { "googlevideo.com", "t.me", "discord.com", "api.openai.com", "yastatic.net", "cdn.jsdelivr.net", "github.com" };
    void Tick()
    {
        _tick++;
        if (_state != ConnState.On) { return; }
        var up = DateTime.Now - _since; Uptime = $"{(int)up.TotalHours:00}:{up.Minutes:00}:{up.Seconds:00}";
        _down = Math.Clamp((_down == 0 ? 60 : _down) + _r.Next(-14, 15), 8, 140); _up = Math.Clamp((_up == 0 ? 18 : _up) + _r.Next(-5, 6), 1, 40);
        _totDown += _down / 8; _totUp += _up / 8; _ping = Math.Clamp(_ping + _r.Next(-4, 5), 12, 400);
        Stats.Add(new Reading(DateTime.Now, _down, _up, _ping)); Array.Copy(DownSeries, 1, DownSeries, 0, 89); DownSeries[89] = _down; Array.Copy(UpSeries, 1, UpSeries, 0, 89); UpSeries[89] = _up;
        SeriesChanged?.Invoke(); RaiseSpeeds(); Raise(nameof(PingNowText), nameof(DownValue), nameof(UpValue)); RaiseStats();
        if (_tick % 2 == 0) Log(_r.Next(14) == 0 ? "WARN" : "INFO", new[] { "route", "dns", "xray", "tun" }[_r.Next(4)], _lines[_r.Next(_lines.Length)].Replace("{h}", _hosts[_r.Next(_hosts.Length)]).Replace("{n}", _r.Next(3, 140).ToString()));
    }
    public void Prefill() { double d = 55, u = 18; var now = DateTime.Now; for (int i = 0; i < 90; i++) { d = Math.Clamp(d + _r.Next(-12, 13), 20, 130); u = Math.Clamp(u + _r.Next(-4, 5), 4, 36); DownSeries[i] = d; UpSeries[i] = u; }
        d = 40; u = 12; for (int i = -1800; i <= 0; i++) { d = Math.Clamp(d + _r.Next(-9, 10) + (i % 240 == 0 ? 35 : 0), 5, 140); u = Math.Clamp(u + _r.Next(-3, 4), 2, 38); Stats.Add(new Reading(now.AddSeconds(i), d, u, 40 + _r.Next(0, 30))); }
        _down = d; _up = u; _totDown = 1840; _totUp = 412; SeriesChanged?.Invoke(); RaiseSpeeds(); RaiseStats(); }
    // ---------- diagnostics ----------
    public ObservableCollection<DiagStep> DiagSteps { get; } = new(); bool _diagBusy; string _diagSummary = "Проверка покажет, на каком шаге возникает проблема.";
    public bool NotDiagBusy => !_diagBusy; public string DiagSummary { get => _diagSummary; private set => Set(ref _diagSummary, value); }
    public Cmd RunDiagCmd => Cmd.Async(async () =>
    {
        if (_diagBusy) return; _diagBusy = true; Raise(nameof(NotDiagBusy)); DiagSteps.Clear(); bool on = IsOn; int warn = 0;
        var plan = new (string name, Func<(bool ok, string detail)> run)[]
        {
            ("Сетевой адаптер", () => (true, "Ethernet · подключён")), ("DNS-разрешение", () => (true, "ответ за 23 мс")),
            ($"Родное ядро · {CurrentCore}", () => on ? (true, "запущено") : (false, "не запущено")),
            ("Туннель (TUN)", () => on ? (true, "адаптер поднят") : (false, "выключен")),
            ("Сервер отвечает", () => on ? (true, $"{_ping} мс") : (CurrentServer is { Ping: > 0 } ? (true, $"{CurrentServer.Ping} мс") : (false, "не проверялся"))),
            ("Трафик идёт", () => on ? (true, $"↓ {_down:0.0} · ↑ {_up:0.0} Мбит/с") : (false, "нет соединения")),
        };
        foreach (var (name, run) in plan)
        {
            var st = new DiagStep { Name = name, Status = "running", Detail = "…" }; DiagSteps.Add(st); await Task.Delay(380 + _r.Next(260));
            var (ok, detail) = run(); st.Detail = detail; st.Status = ok ? "ok" : "warn"; if (!ok) warn++;
        }
        DiagSummary = warn == 0 ? "Всё в порядке: соединение работает." : $"Замечаний: {warn}. {(on ? "Проверьте сервер." : "Нажмите на сферу, чтобы подключиться.")}";
        _diagBusy = false; Raise(nameof(NotDiagBusy));
    });

    // ---------- chart, peaks, launches ----------
    int _range = 1; bool _showDown = true, _showUp = true, _chartOpen;
    public string[] ChartRangeNames { get; } = { "1 минута", "5 минут", "15 минут", "1 час" };
    public int ChartRange { get => _range; set { if (Set(ref _range, value)) Raise(nameof(RangeSeconds), nameof(AvgDownText), nameof(AvgUpText)); } }
    public int RangeSeconds => _range switch { 0 => 60, 1 => 300, 2 => 900, _ => 3600 };
    public bool ShowDown { get => _showDown; set => Set(ref _showDown, value); } public bool ShowUp { get => _showUp; set => Set(ref _showUp, value); }
    public bool ChartOpen { get => _chartOpen; private set => Set(ref _chartOpen, value); }
    public Cmd OpenChartCmd => new(() => ChartOpen = true); public Cmd CloseChartCmd => new(() => ChartOpen = false);
    void RaiseStats() => Raise(nameof(PeakDownLine), nameof(PeakUpLine), nameof(PeakDownSub), nameof(PeakUpSub), nameof(SessionDownText), nameof(SessionUpText), nameof(LaunchesLine), nameof(PeakDownText), nameof(PeakUpText), nameof(PeakDownWhen), nameof(PeakUpWhen), nameof(AvgDownText), nameof(AvgUpText), nameof(SessionText), nameof(SessionPeakText), nameof(LaunchesText), nameof(LaunchesSince), nameof(TotalText));
    public string PeakDownSub => $"Мбит/с · {Stats.PeakDownWhen}"; public string PeakUpSub => $"Мбит/с · {Stats.PeakUpWhen}";
    public string SessionDownText => $"↓ {TrafficStats.Bytes(Stats.SessionDownMb)}"; public string SessionUpText => $"↑ {TrafficStats.Bytes(Stats.SessionUpMb)}";
    public string PeakDownLine => $"Пик {Stats.PeakDown:0.0} · {Stats.PeakDownWhen}"; public string PeakUpLine => $"Пик {Stats.PeakUp:0.0} · {Stats.PeakUpWhen}";
    public string LaunchesLine => $"Запусков приложения: {Stats.Launches} · с {Stats.FirstLaunch:dd.MM.yyyy}";
    public string PeakDownText => $"{Stats.PeakDown:0.0}"; public string PeakUpText => $"{Stats.PeakUp:0.0}"; public string PeakDownWhen => Stats.PeakDownWhen; public string PeakUpWhen => Stats.PeakUpWhen;
    public string AvgDownText => $"{Stats.Average(RangeSeconds).down:0.0}"; public string AvgUpText => $"{Stats.Average(RangeSeconds).up:0.0}";
    public string SessionText => $"↓ {TrafficStats.Bytes(Stats.SessionDownMb)}  ↑ {TrafficStats.Bytes(Stats.SessionUpMb)}"; public string SessionPeakText => $"Пик сеанса: ↓ {Stats.SessionPeakDown:0.0}  ↑ {Stats.SessionPeakUp:0.0}";
    public string LaunchesText => Stats.Launches.ToString(); public string LaunchesSince => $"с {Stats.FirstLaunch:dd.MM.yyyy}"; public string TotalText => $"↓ {TrafficStats.Bytes(Stats.TotalDownMb)}  ↑ {TrafficStats.Bytes(Stats.TotalUpMb)}";
    public double DownValue => _down; public double UpValue => _up;

    // ---------- servers ----------
    public List<ServerItem> All { get; }
    readonly HashSet<string> _collapsed = new();
    string _search = ""; int _protoFilter; string _sortKey = "ping"; bool _sortDesc; bool _favOnly; ServerItem? _sel; ServerRow? _selRow;
    IReadOnlyList<ServerRow> _rows = Array.Empty<ServerRow>(); string _count = "";
    public IReadOnlyList<ServerRow> Rows { get => _rows; private set => Set(ref _rows, value); }
    public string CountText { get => _count; private set => Set(ref _count, value); }
    public string Search { get => _search; set { if (Set(ref _search, value)) Rebuild(); } }
    public int ProtoFilter { get => _protoFilter; set { if (Set(ref _protoFilter, value)) Rebuild(); } }
    public Cmd SortCmd => new(p => { var k = p as string ?? "ping"; if (_sortKey == k) _sortDesc = !_sortDesc; else { _sortKey = k; _sortDesc = false; } Rebuild(); Raise(nameof(MarkName), nameof(MarkGroup), nameof(MarkProto), nameof(MarkCore), nameof(MarkCountry), nameof(MarkPing)); });
    string Mark(string k) => _sortKey != k ? "" : _sortDesc ? "▼" : "▲";
    public string MarkName => Mark("name"); public string MarkGroup => Mark("group"); public string MarkProto => Mark("proto"); public string MarkCore => Mark("core"); public string MarkCountry => Mark("country"); public string MarkPing => Mark("ping");
    public bool FavOnly { get => _favOnly; set { if (Set(ref _favOnly, value)) Rebuild(); } }
    public string[] ProtoNames { get; } = { "Все протоколы", "VLESS", "Hysteria2", "VMess / Trojan", "WireGuard", "Прочие" };
    public string[] SortNames { get; } = { "По пингу", "По имени", "По провайдеру" };
    public string[] GroupNames { get; } = { "Без групп", "По провайдеру", "По стране", "По протоколу" };
    public ServerItem? Selected { get => _sel; private set { if (Set(ref _sel, value)) Raise(nameof(HasSelected), nameof(NoSelected), nameof(SelectedDetails)); } }
    public bool HasSelected => _sel != null; public bool NoSelected => _sel == null; public IReadOnlyList<KV> SelectedDetails => _sel?.Details ?? Array.Empty<KV>();
    public ServerRow? SelectedRow { get => _selRow; set { if (Set(ref _selRow, value)) Selected = value?.Server; } }
    string GroupKey(ServerItem s) => Cfg.GroupMode switch { 1 => s.Group, 2 => s.Country, 3 => s.Proto, _ => "" };
    bool ProtoMatch(ServerItem s) => _protoFilter switch { 0 => true, 1 => s.Proto.StartsWith("VLESS"), 2 => s.Proto == "Hysteria2", 3 => s.Proto is "VMess" or "Trojan", 4 => s.Proto is "WireGuard" or "AmneziaWG", _ => !(s.Proto.StartsWith("VLESS") || s.Proto is "Hysteria2" or "VMess" or "Trojan" or "WireGuard") };
    public void Rebuild()
    {
        var q = All.Where(s => ProtoMatch(s) && (!_favOnly || s.Favorite) && (_search.Length == 0 || s.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) || s.Group.Contains(_search, StringComparison.OrdinalIgnoreCase) || s.Proto.Contains(_search, StringComparison.OrdinalIgnoreCase) || s.Address.Contains(_search)));
        Func<ServerItem, object> sortBy = _sortKey switch { "name" => s => s.Name, "group" => s => s.Group, "proto" => s => s.Proto, "core" => s => s.Core, "country" => s => s.Country, _ => s => s.Ping <= 0 ? int.MaxValue : s.Ping };
        q = _sortDesc ? q.OrderByDescending(sortBy).ThenBy(s => s.Name) : q.OrderBy(sortBy).ThenBy(s => s.Name);
        var list = q.ToList(); var rows = new List<ServerRow>(list.Count + 16);
        if (Cfg.GroupMode == 0) rows.AddRange(list.Select(s => new ServerRow { Server = s }));
        else foreach (var g in list.GroupBy(GroupKey).OrderByDescending(g => g.Count()))
            {
                var hdr = new ServerRow { IsHeader = true, Title = g.Key, Count = g.Count(), Expanded = !_collapsed.Contains(g.Key) }; var key = g.Key;
                hdr.ToggleCmd = new Cmd(() => { if (!_collapsed.Add(key)) _collapsed.Remove(key); Rebuild(); }); rows.Add(hdr);
                if (hdr.Expanded) rows.AddRange(g.Select(s => new ServerRow { Server = s }));
            }
        Rows = rows; CountText = $"{list.Count} из {All.Count}"; if (_sel != null) _selRow = rows.FirstOrDefault(r => r.Server == _sel); Raise(nameof(SelectedRow)); RefreshTop();
    }
    public void FocusServer(ServerItem s) { Search = s.Name; SelectedRow = Rows.FirstOrDefault(r => r.Server == s); }
    public Cmd TestAllCmd { get; } public Cmd CancelTestCmd { get; } public Cmd ConnectSelectedCmd { get; } public Cmd PingSelectedCmd { get; } public Cmd FavoriteCmd { get; } public Cmd DeleteCmd { get; } public Cmd EditCmd { get; }
    public Cmd AddServerCmd { get; } public Cmd CopyLinkCmd { get; } public Cmd ImportCmd { get; } public Cmd ExpandAllCmd { get; } public Cmd CollapseAllCmd { get; }
    CancellationTokenSource? _testCts; bool _testing; int _testPct; string _testText = "";
    public bool Testing { get => _testing; private set { if (Set(ref _testing, value)) Raise(nameof(NotTesting), nameof(TestButtonText)); } }
    public string TestButtonText => _testing ? "Остановить" : "Проверить все";
    public Cmd TestToggleCmd => new(() => { if (_testing) _testCts?.Cancel(); else TestAllCmd.Execute(null); }); public bool NotTesting => !_testing;
    public int TestPercent { get => _testPct; private set => Set(ref _testPct, value); } public string TestText { get => _testText; private set => Set(ref _testText, value); }
    async Task TestAll()
    {
        if (Testing) return; _testCts = new(); var ct = _testCts.Token; Testing = true; var arr = All.ToArray(); int done = 0;
        try
        {
            for (int i = 0; i < arr.Length; i += 50)
            {
                ct.ThrowIfCancellationRequested(); await Task.Delay(40, ct);
                foreach (var s in arr.Skip(i).Take(50)) s.Ping = _r.Next(12) == 0 ? 9999 : _r.Next(18, 460);
                done = Math.Min(arr.Length, i + 50); TestPercent = done * 100 / arr.Length; TestText = $"{done} / {arr.Length}";
            }
            ShowToast("Проверка завершена"); Rebuild();
        }
        catch (OperationCanceledException) { ShowToast("Проверка остановлена"); Rebuild(); }
        finally { Testing = false; TestPercent = 0; TestText = ""; }
    }
    public IReadOnlyList<ServerItem> Top { get; private set; } = Array.Empty<ServerItem>();
    void RefreshTop() { Top = All.Where(s => s.Ping is > 0 and < 9999).OrderBy(s => s.Ping).Take(5).ToList(); Raise(nameof(Top)); }

    // ---------- subscriptions ----------
    public ObservableCollection<SubscriptionItem> Subs { get; } public SubscriptionItem? SelectedSub { get => _selSub; set { if (Set(ref _selSub, value)) Raise(nameof(HasSub)); } } SubscriptionItem? _selSub; public bool HasSub => _selSub != null;
    public Cmd AddSubCmd { get; } public Cmd RemoveSubCmd { get; } public Cmd UpdateAllCmd { get; } public Cmd UpdateSubCmd { get; }
    bool _subBusy; public bool SubBusy { get => _subBusy; private set { Set(ref _subBusy, value); Raise(nameof(SubIdle)); } } public bool SubIdle => !_subBusy;
    async Task UpdateSub(SubscriptionItem s) { s.Status = "Обновляется…"; await Task.Delay(800 + _r.Next(600)); s.Updated = "сейчас"; s.Status = "Обновлено"; }
    async Task UpdateAllSubs() { SubBusy = true; foreach (var s in Subs.ToList()) await UpdateSub(s); SubBusy = false; ShowToast("Подписки обновлены"); }

    // ---------- routing ----------
    public ObservableCollection<RuleItem> Rules { get; } public RuleItem? SelectedRule { get => _selRule; set => Set(ref _selRule, value); } RuleItem? _selRule;
    public string[] DefaultOutbounds { get; } = { "Прокси", "Напрямую" }; int _defOut; public int DefaultOutbound { get => _defOut; set { if (Set(ref _defOut, value)) Raise(nameof(RuleJson)); } }
    public Cmd AddRuleCmd { get; } public Cmd RemoveRuleCmd { get; } public Cmd RuleUpCmd { get; } public Cmd RuleDownCmd { get; } public Cmd ApplyRoutingCmd { get; }
    void MoveRule(int d) { var r = SelectedRule; if (r == null) return; int i = Rules.IndexOf(r), j = i + d; if (j < 0 || j >= Rules.Count) return; Rules.Move(i, j); SelectedRule = r; Raise(nameof(RuleJson)); }
    public string RuleJson
    {
        get
        {
            var sb = new StringBuilder("{\n  \"route\": {\n    \"rules\": [\n"); var on = Rules.Where(r => r.Enabled).ToList();
            for (int i = 0; i < on.Count; i++)
            {
                var r = on[i]; string key = r.Kind switch { "Домен" => "domain", "Суффикс домена" => "domain_suffix", "IP / CIDR" => "ip_cidr", "Процесс" => "process_name", "Набор правил" => "rule_set", _ => "port" };
                string outb = r.Action switch { "Прокси" => "proxy", "Напрямую" => "direct", _ => "block" };
                sb.Append($"      {{ \"{key}\": [\"{r.Match}\"], \"outbound\": \"{outb}\" }}{(i < on.Count - 1 ? "," : "")}\n");
            }
            sb.Append($"    ],\n    \"final\": \"{(DefaultOutbound == 0 ? "proxy" : "direct")}\"\n  }}\n}}"); return sb.ToString();
        }
    }

    // ---------- zapret / masking ----------
    public ObservableCollection<PresetItem> Presets { get; } public PresetItem? SelectedPreset { get => _selPreset; set => Set(ref _selPreset, value); } PresetItem? _selPreset;
    public Cmd TogglePresetCmd { get; } public Cmd TunePresetCmd { get; } public Cmd ImportPresetCmd { get; }

    // ---------- services ----------
    public ObservableCollection<ServiceItem> Services { get; } public ServiceItem? SelectedService { get => _selSvc; set => Set(ref _selSvc, value); } ServiceItem? _selSvc;
    public Cmd PinCmd { get; } public Cmd UnpinCmd { get; }

    // ---------- logs ----------
    readonly List<LogLine> _logs = new(); IReadOnlyList<LogLine> _vis = Array.Empty<LogLine>(); string _logQ = ""; int _logLvl; bool _logPause;
    public IReadOnlyList<LogLine> LogVisible { get => _vis; private set => Set(ref _vis, value); }
    public string[] LevelNames { get; } = { "Все уровни", "INFO и выше", "WARN и выше", "Только ERROR" };
    public int LogLevel { get => _logLvl; set { if (Set(ref _logLvl, value)) RefreshLogs(); } } public string LogQuery { get => _logQ; set { if (Set(ref _logQ, value)) RefreshLogs(); } }
    public bool LogPaused { get => _logPause; set { if (Set(ref _logPause, value) && !value) RefreshLogs(); } }
    public Cmd ClearLogCmd { get; } public Cmd SaveLogCmd { get; }
    public void Log(string level, string src, string text)
    {
        _logs.Add(new LogLine { Time = DateTime.Now.ToString("HH:mm:ss"), Level = level, Source = src, Text = text }); if (_logs.Count > 600) _logs.RemoveRange(0, 100);
        if (!_logPause) RefreshLogs();
    }
    static int Rank(string l) => l switch { "ERROR" => 3, "WARN" => 2, "INFO" => 1, _ => 0 };
    void RefreshLogs() { int min = _logLvl switch { 1 => 1, 2 => 2, 3 => 3, _ => 0 }; LogVisible = _logs.Where(l => Rank(l.Level) >= min && (_logQ.Length == 0 || l.Text.Contains(_logQ, StringComparison.OrdinalIgnoreCase) || l.Source.Contains(_logQ, StringComparison.OrdinalIgnoreCase))).TakeLast(300).ToList(); }
    public IReadOnlyList<LogLine> RecentLog => _logs.TakeLast(5).Reverse().ToList();

    // ---------- history ----------
    public List<HistoryItem> HistoryAll { get; } IReadOnlyList<HistoryItem> _hist = Array.Empty<HistoryItem>(); int _histRange = 2;
    public string[] RangeNames { get; } = { "Сегодня", "Неделя", "Всё время" }; public IReadOnlyList<ProcStat> Procs { get; }
    public IReadOnlyList<HistoryItem> History { get => _hist; private set => Set(ref _hist, value); }
    public int HistRange { get => _histRange; set { if (Set(ref _histRange, value)) RefreshHistory(); } }
    string _histTotal = ""; public string HistoryTotal { get => _histTotal; private set => Set(ref _histTotal, value); }
    void RefreshHistory() { var from = _histRange switch { 0 => DateTime.Today, 1 => DateTime.Now.AddDays(-7), _ => DateTime.MinValue }; History = HistoryAll.Where(h => h.When >= from).ToList(); HistoryTotal = $"{History.Count} подключений"; }

    // ---------- updates / cores / sharing ----------
    public ObservableCollection<CoreInfo> Cores { get; } public CoreInfo? SelectedCore { get => _selCore; set => Set(ref _selCore, value); } CoreInfo? _selCore; public ObservableCollection<ClientItem> Clients { get; }
    public Cmd CheckUpdatesCmd { get; } public Cmd InstallUpdateCmd { get; } public Cmd UpdateCoreCmd { get; } public Cmd ClearClientsCmd { get; } public Cmd ResetCmd { get; } public Cmd DiagCmd { get; }
    string _updText = "Версия 0.8.138 — актуальная"; int _updPct; bool _updAvail, _updBusy;
    public string UpdateText { get => _updText; private set => Set(ref _updText, value); } public int UpdatePercent { get => _updPct; private set => Set(ref _updPct, value); }
    public bool UpdateAvailable { get => _updAvail; private set => Set(ref _updAvail, value); } public bool UpdateBusy { get => _updBusy; private set => Set(ref _updBusy, value); }
    async Task CheckUpdates() { UpdateBusy = true; UpdateText = "Проверка обновлений…"; await Task.Delay(1100); UpdateBusy = false; UpdateAvailable = true; UpdateText = "Доступна новая версия: v0.8.139"; }
    async Task InstallUpdate() { UpdateBusy = true; for (int i = 0; i <= 100; i += 4) { UpdatePercent = i; UpdateText = $"Загрузка: {i}%"; await Task.Delay(45); } UpdateText = "Установка и перезапуск…"; await Task.Delay(900); UpdateBusy = false; UpdateAvailable = false; UpdatePercent = 0; UpdateText = "Версия 0.8.139 — актуальная (демо: перезапуск не выполняется)"; }
    async Task UpdateCore(CoreInfo c) { c.Busy = true; c.Status = "Загрузка…"; for (int i = 0; i <= 100; i += 10) { c.Progress = i; await Task.Delay(70); } c.Busy = false; c.Progress = 0; c.Status = "Актуально"; ShowToast($"{c.Name} обновлён"); }
}
