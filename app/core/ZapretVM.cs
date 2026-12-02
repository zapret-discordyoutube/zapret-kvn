using System.Collections.ObjectModel;
using Kvn.Services;
using Kvn.Zapret;
namespace Kvn.Core;

public sealed class PresetItem
{
    public string Name { get; init; } = ""; public string Description { get; init; } = ""; public string Summary { get; init; } = ""; public int Args { get; init; }
    public string Sub => Description.Length > 0 ? Description : Summary;
}

public sealed class StrategyItem
{
    public string Id { get; init; } = ""; public string Name { get; init; } = ""; public string Label { get; init; } = ""; public string LabelTitle { get; init; } = ""; public string Description { get; init; } = ""; public string Author { get; init; } = "";
    public string Sub => string.Join(" · ", new[] { LabelTitle, Author, Description }.Where(x => x.Length > 0));
}

/// The dialog of a preset: its name, description and the winws2 arguments, one per line.
public sealed class PresetEditVM : Obs
{
    string _name = "", _desc = "", _text = "", _error = "";
    public bool IsNew { get; init; } = true;
    public string Name { get => _name; set { Set(ref _name, value); Raise(nameof(Valid)); } }
    public string Description { get => _desc; set => Set(ref _desc, value); }
    public string Text { get => _text; set { Set(ref _text, value); Raise(nameof(Valid)); } }
    public string Error { get => _error; set => Set(ref _error, value); }
    public bool Valid => Name.Trim().Length > 0 && Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && Text.Split('\n').Any(l => l.Trim().Length > 0 && !l.Trim().StartsWith('#'));
    public bool NameEditable => IsNew;
}

/// The dialog that picks the strategy for one kind of server: a searchable catalog (the vendored upstream plus local overrides), or the person's own `--lua-desync` lines.
public sealed class StrategyPickVM : Obs
{
    readonly List<StrategyItem> _all; string _query = "", _custom = "", _error = ""; StrategyItem? _selected; bool _useCustom;
    public StrategyPickVM(string kindTitle, string protocols, IEnumerable<StrategyItem> all, string currentId, string customText)
    {
        KindTitle = kindTitle; Protocols = protocols; _all = all.ToList(); _custom = customText; _useCustom = currentId == Strategies.CustomId;
        _selected = _all.FirstOrDefault(s => s.Id == currentId); Refilter();
    }
    public string KindTitle { get; } public string Protocols { get; }
    public ObservableCollection<StrategyItem> Items { get; } = new();
    public string Query { get => _query; set { if (Set(ref _query, value)) Refilter(); } }
    public StrategyItem? Selected { get => _selected; set { if (Set(ref _selected, value) && value is not null) UseCustom = false; } }
    public bool UseCustom { get => _useCustom; set { if (Set(ref _useCustom, value)) Raise(nameof(Valid)); } }
    public string Custom { get => _custom; set { Set(ref _custom, value); Raise(nameof(Valid)); } }
    public string Error { get => _error; private set => Set(ref _error, value); }
    public string Count => $"Найдено: {Items.Count} из {_all.Count}";
    public bool Valid
    {
        get
        {
            if (!UseCustom) return Selected is not null;
            try { Strategies.ValidateCustom(Custom); Error = ""; return true; } catch (ArgumentException e) { Error = e.Message; return false; }
        }
    }
    /// The id to store: the catalog's, or "custom" with the text.
    public string ChosenId => UseCustom ? Strategies.CustomId : Selected?.Id ?? "";
    void Refilter()
    {
        var q = _query.Trim().ToLowerInvariant(); Items.Clear();
        foreach (var s in _all.Where(s => q.Length == 0 || (s.Id + " " + s.Name + " " + s.Description + " " + s.Author + " " + s.LabelTitle).ToLowerInvariant().Contains(q))) Items.Add(s);
        Raise(nameof(Count));
    }
}

/// The Zapret page: whether winws2 runs, the preset for sites, and the bypass of the VPN server itself per kind of server.
public sealed class ZapretVM : Obs
{
    readonly ZapretService _svc; readonly Settings _cfg; readonly Func<IDialogs?> _dialogs; readonly Action<string> _toast; readonly Action<string, string, string> _log; readonly Action<Action> _post;
    PresetItem? _selected; bool _busy;
    public ObservableCollection<PresetItem> Presets { get; } = new();
    /// A connection runs and a target setting changed: the VPN must restart to take the new rule.
    public event Action? ReconnectNeeded;
    public Cmd ToggleCmd { get; } public Cmd NewCmd { get; } public Cmd EditCmd { get; } public Cmd DeleteCmd { get; } public Cmd PickTcpCmd { get; } public Cmd PickQuicCmd { get; } public Cmd PickWireguardCmd { get; } public Cmd RefreshCmd { get; }

    public ZapretVM(ZapretService svc, Settings cfg, Func<IDialogs?> dialogs, Action<string> toast, Action<string, string, string> log, Action<Action> post)
    {
        _svc = svc; _cfg = cfg; _dialogs = dialogs; _toast = toast; _log = log; _post = post;
        ToggleCmd = Cmd.Async(ToggleAsync, e => Failed(e)); NewCmd = Cmd.Async(NewAsync, e => Failed(e)); EditCmd = Cmd.Async(EditAsync, e => Failed(e)); DeleteCmd = Cmd.Async(DeleteAsync, e => Failed(e));
        PickTcpCmd = Cmd.Async(() => PickAsync("tcp"), e => Failed(e)); PickQuicCmd = Cmd.Async(() => PickAsync("quic"), e => Failed(e)); PickWireguardCmd = Cmd.Async(() => PickAsync("wireguard"), e => Failed(e));
        RefreshCmd = new Cmd(Reload);
        _svc.Manager.PlanChanged += _ => _post(() => RaiseStatus()); _svc.Manager.Stopped += () => _post(() => RaiseStatus());
        _svc.Log += l => _post(() => _log("INFO", "zapret", l.StartsWith("[zapret] ") ? l[9..] : l)); _svc.Manager.Error += e => _post(() => { _log("ERROR", "zapret", e); _toast(e); });
        _cfg.PropertyChanged += (_, e) => { if (e.PropertyName?.StartsWith("Zapret") == true) _post(() => RaiseTargets()); };
        Reload();
    }
    void Failed(Exception e) { _log("ERROR", "zapret", e.Message); _toast(e.Message); _busy = false; Raise(nameof(Idle)); RaiseStatus(); }

    // ---- presets ----
    public PresetItem? Selected { get => _selected; set { if (Set(ref _selected, value)) { if (value is not null && value.Name != _cfg.ZapretPreset) _cfg.ZapretPreset = value.Name; Raise(nameof(HasSelected), nameof(PresetName)); } } }
    public bool HasSelected => _selected is not null;
    public string PresetName => _selected?.Name ?? "не выбран";
    public bool Available => _svc.Available;
    public bool Missing => !_svc.Available;
    public bool Idle => !_busy;
    void Reload()
    {
        var keep = _cfg.ZapretPreset; Presets.Clear();
        foreach (var i in _svc.Manager.Presets.ListInfos()) Presets.Add(new PresetItem { Name = i.Name, Description = i.Description, Summary = i.Summary.Short(), Args = i.ArgCount });
        _selected = Presets.FirstOrDefault(p => p.Name == keep) ?? Presets.FirstOrDefault(p => p.Name == _svc.Manager.Presets.Default()); if (_selected is not null && _selected.Name != keep && keep.Length == 0) _cfg.ZapretPreset = _selected.Name;
        Raise(nameof(Selected)); Raise(nameof(HasSelected)); Raise(nameof(Available)); Raise(nameof(Missing)); RaiseStatus();
    }

    // ---- state ----
    public bool Running => _svc.Manager.Running;
    public bool SitesOn => _svc.SitesOn && _svc.Manager.Running;
    public string StatusTitle => !_svc.Available ? "Zapret не установлен" : SitesOn ? "Zapret работает" : Running ? "Работает только правило для VPN-сервера" : "Zapret выключен";
    public string StatusSub => !_svc.Available ? "Папка zapret с winws2.exe не найдена рядом с приложением" : SitesOn ? $"Пресет «{_cfg.ZapretPreset}»" + (_svc.Manager.Plan?.Rule is not null ? " и правило для выбранного VPN-сервера" : "") : Running ? "Обход сайтов не включён: правило нужно, чтобы подключиться к серверу" : "Обход блокировок сайтов не запущен";
    public string ToggleText => _busy ? "…" : SitesOn ? "Остановить" : "Запустить";
    void RaiseStatus() { Raise(nameof(Running)); Raise(nameof(SitesOn)); Raise(nameof(StatusTitle)); Raise(nameof(StatusSub)); Raise(nameof(ToggleText)); }
    async Task ToggleAsync()
    {
        if (_busy) return; _busy = true; Raise(nameof(Idle)); RaiseStatus();
        try
        {
            if (SitesOn) { await _svc.StopSitesAsync(); _toast("Zapret остановлен"); }
            else
            {
                if (_selected is null) { _toast("Сначала выберите пресет"); return; }
                _cfg.ZapretPreset = _selected.Name; var ok = await _svc.StartSitesAsync(_selected.Name); _toast(ok ? $"Zapret запущен: {_selected.Name}" : "winws2 не запустился: подробности в журнале");
            }
        }
        finally { _busy = false; Raise(nameof(Idle)); RaiseStatus(); }
    }

    async Task NewAsync()
    {
        var dlg = _dialogs(); if (dlg is null) return; var vm = new PresetEditVM { IsNew = true, Text = "# winws2 arguments, one per line\n" };
        if (_selected is not null) vm.Text = _svc.Manager.Presets.ReadText(_selected.Name).Split('\n').Where(l => !l.TrimStart().StartsWith("# Preset:") && !l.TrimStart().StartsWith("# Created:") && !l.TrimStart().StartsWith("# Modified:") && !l.TrimStart().StartsWith("# Description:")).Aggregate("", (a, l) => a + l + "\n").TrimStart('\n');
        if (!await dlg.Edit("Новый пресет", vm, "Сохранить") || !vm.Valid) return;
        var name = vm.Name.Trim(); if (File.Exists(_svc.Manager.Presets.PathOf(name))) { _toast($"Пресет «{name}» уже есть: выберите его и нажмите «Править»"); return; }
        _svc.Manager.Presets.Save(name, vm.Text, vm.Description.Trim()); Reload(); Selected = Presets.FirstOrDefault(p => p.Name == name); _toast($"Пресет «{name}» сохранён");
    }

    async Task EditAsync()
    {
        var dlg = _dialogs(); if (dlg is null || _selected is null) return; var name = _selected.Name; var text = _svc.Manager.Presets.ReadText(name);
        var vm = new PresetEditVM { IsNew = false, Name = name, Description = _selected.Description, Text = string.Join("\n", Kvn.Import.LinkParser.SplitLines(text).Where(l => !new[] { "# Preset:", "# Description:", "# Created:", "# Modified:" }.Any(k => l.TrimStart().StartsWith(k)))).Trim('\n') };
        if (!await dlg.Edit($"Пресет «{name}»", vm, "Сохранить") || !vm.Valid) return;
        _svc.Manager.Presets.Save(name, vm.Text, vm.Description.Trim()); Reload(); Selected = Presets.FirstOrDefault(p => p.Name == name);
        // A running preset is restarted on the new text.
        if (SitesOn && _cfg.ZapretPreset == name) { await _svc.StartSitesAsync(name); }
        _toast($"Пресет «{name}» сохранён");
    }

    async Task DeleteAsync()
    {
        var dlg = _dialogs(); if (dlg is null || _selected is null) return; var name = _selected.Name;
        if (SitesOn && _cfg.ZapretPreset == name) { _toast("Сначала остановите Zapret"); return; }
        if (!await dlg.Confirm($"Удалить пресет «{name}»?", "Файл пресета будет удалён с диска.", "Удалить")) return;
        _svc.Manager.Presets.Delete(name); if (_cfg.ZapretPreset == name) _cfg.ZapretPreset = ""; Reload(); _toast($"Пресет «{name}» удалён");
    }

    // ---- the bypass of the VPN server itself ----
    public bool TcpEnabled { get => _cfg.ZapretTcpEnabled; set { _cfg.ZapretTcpEnabled = value; TargetsChanged(); } }
    public bool QuicEnabled { get => _cfg.ZapretQuicEnabled; set { _cfg.ZapretQuicEnabled = value; TargetsChanged(); } }
    public bool WireguardEnabled { get => _cfg.ZapretWireguardEnabled; set { _cfg.ZapretWireguardEnabled = value; TargetsChanged(); } }
    public string TcpStrategyName => StrategyName("tcp"); public string QuicStrategyName => StrategyName("quic"); public string WireguardStrategyName => StrategyName("wireguard");
    public string TcpHint => Hint("tcp"); public string QuicHint => Hint("quic"); public string WireguardHint => Hint("wireguard");
    static string Hint(string kind) => Endpoints.KindProtocols[kind];
    string StrategyName(string kind)
    {
        var t = _cfg.ZapretTargets(); var id = t.StrategyId(kind); if (id == Strategies.CustomId) return "своя стратегия";
        var catalog = Strategies.LoadCatalog(_svc.Manager.Presets.Directory.Length > 0 ? Path.GetDirectoryName(_svc.Manager.Presets.Directory)! : "", kind == "tcp" ? Transport.Tcp : Transport.Udp);
        return catalog.TryGetValue(id, out var s) ? s.Name : $"{id} (нет в каталоге)";
    }
    void RaiseTargets() { Raise(nameof(TcpEnabled)); Raise(nameof(QuicEnabled)); Raise(nameof(WireguardEnabled)); Raise(nameof(TcpStrategyName)); Raise(nameof(QuicStrategyName)); Raise(nameof(WireguardStrategyName)); RaiseStatus(); }
    void TargetsChanged() { RaiseTargets(); ReconnectNeeded?.Invoke(); }

    async Task PickAsync(string kind)
    {
        var dlg = _dialogs(); if (dlg is null) return; var t = _cfg.ZapretTargets(); var transport = kind == "tcp" ? Transport.Tcp : Transport.Udp;
        var dir = Path.GetDirectoryName(_svc.Manager.Presets.Directory)!;
        var order = Strategies.Labels.Select((l, i) => (l, i)).ToDictionary(x => x.l, x => x.i);
        var items = Strategies.LoadCatalog(dir, transport).Values.OrderBy(s => order.TryGetValue(s.Label, out var i) ? i : 99).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new StrategyItem { Id = s.StrategyId, Name = s.Name, Label = s.Label, LabelTitle = s.LabelTitle, Description = s.Description, Author = s.Author }).ToList();
        var vm = new StrategyPickVM(Endpoints.KindTitles[kind], Endpoints.KindProtocols[kind], items, t.StrategyId(kind), t.CustomArgs(kind));
        if (!await dlg.Edit($"Стратегия: {Endpoints.KindTitles[kind]}", vm, "Выбрать") || !vm.Valid) return;
        var id = vm.ChosenId; var custom = vm.UseCustom ? vm.Custom : t.CustomArgs(kind);
        switch (kind)
        {
            case "tcp": _cfg.ZapretTcpStrategy = id; _cfg.ZapretTcpCustom = custom; break;
            case "quic": _cfg.ZapretQuicStrategy = id; _cfg.ZapretQuicCustom = custom; break;
            default: _cfg.ZapretWireguardStrategy = id; _cfg.ZapretWireguardCustom = custom; break;
        }
        TargetsChanged();
    }
}
