using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Kvn.Routing;
using Kvn.Services;
namespace Kvn.Core;

public sealed class RuleRow
{
    public int Index { get; init; } public string Match { get; init; } = ""; public string Action { get; init; } = ""; public string Number => (Index + 1).ToString();
    /// What the app does with this rule at launch, if anything (shown under the rule).
    public string Note { get; init; } = ""; public bool HasNote => Note.Length > 0;
}

/// The dialog of a simple rule: sites, addresses and programs as lines, and where to send them.
public sealed class SimpleRuleVM : Obs
{
    string _sites = "", _ips = "", _programs = "", _errors = ""; int _target; bool _except;
    public string[] Targets { get; } = { "Через VPN", "Напрямую", "Блокировать" };
    public int Target { get => _target; set { if (Set(ref _target, value)) Raise(nameof(CanExcept)); } }
    public string Sites { get => _sites; set => Set(ref _sites, value); } public string Ips { get => _ips; set => Set(ref _ips, value); } public string Programs { get => _programs; set => Set(ref _programs, value); }
    /// "Except Russian sites" makes sense only for a rule that leads into the tunnel.
    public bool ExceptRussian { get => _except; set => Set(ref _except, value); } public bool CanExcept => Target == 0;
    public string Errors { get => _errors; set => Set(ref _errors, value); }
    public string TargetValue => Target switch { 1 => "direct", 2 => SimpleRule.Block, _ => RouteDocument.ProxyTag };
}

/// The routing pages work on the user's own sing-box JSON: a list of the rules, a simple-rule form, the TUN bypass list, a site checker and the raw editor. Nothing here is a policy of the app's.
public sealed class RoutingVM : Obs
{
    readonly RoutingConfig _cfg; readonly AppPaths _paths; readonly Func<IDialogs?> _dialogs; readonly Action<string> _toast; readonly Action<string, string, string> _log; readonly Action<Action> _post;
    RuleRow? _selected; string _bypass = "", _bypassNote = "", _host = "", _verdict = "", _text = "", _textStatus = ""; bool _tun, _busy, _textDirty;
    public ObservableCollection<RuleRow> Rules { get; } = new();
    /// The config changed and a connection runs: it must restart to take the change.
    public event Action? ReconnectNeeded;
    public Cmd AddRuleCmd { get; } public Cmd RemoveRuleCmd { get; } public Cmd UpCmd { get; } public Cmd DownCmd { get; } public Cmd SaveBypassCmd { get; } public Cmd CheckSiteCmd { get; } public Cmd SaveTextCmd { get; } public Cmd CheckTextCmd { get; } public Cmd ResetCmd { get; } public Cmd ReloadCmd { get; }

    public RoutingVM(RoutingConfig cfg, AppPaths paths, Func<IDialogs?> dialogs, Action<string> toast, Action<string, string, string> log, Action<Action> post)
    {
        _cfg = cfg; _paths = paths; _dialogs = dialogs; _toast = toast; _log = log; _post = post;
        AddRuleCmd = Cmd.Async(AddRuleAsync, Failed); RemoveRuleCmd = Cmd.Async(RemoveAsync, Failed); UpCmd = new Cmd(() => Move(-1)); DownCmd = new Cmd(() => Move(1));
        SaveBypassCmd = Cmd.Async(SaveBypassAsync, Failed); CheckSiteCmd = Cmd.Async(CheckSiteAsync, Failed); SaveTextCmd = Cmd.Async(SaveTextAsync, Failed); CheckTextCmd = Cmd.Async(CheckTextAsync, Failed);
        ResetCmd = Cmd.Async(ResetAsync, Failed); ReloadCmd = new Cmd(Reload);
        _cfg.Changed += () => _post(() => { Reload(); ReconnectNeeded?.Invoke(); });
        Reload();
    }
    void Failed(Exception e) { _log("ERROR", "routing", e.Message); _toast(e.Message); }

    public void Reload()
    {
        var (doc, text, notice) = _cfg.Load(); if (notice.Length > 0) { _log("WARN", "routing", notice); }
        Rules.Clear(); var keep = _selected?.Index ?? -1;
        if (doc is not null)
        {
            int i = 0; foreach (var rule in RoutingConfig.Rules(doc)) { Rules.Add(new RuleRow { Index = i++, Match = Catalog.MatchSummary(rule), Action = Catalog.ActionSummary(rule), Note = RouteDocument.AppOwnedNote("route.rules", rule) }); }
            _bypass = string.Join("\n", TunBypass.Current(doc)); _bypassNote = TunBypass.Summary(TunBypass.Current(doc));
        }
        _selected = Rules.FirstOrDefault(r => r.Index == keep); _text = text; _textDirty = false; _textStatus = doc is null ? "Конфиг не читается: " + notice : "";
        Raise(nameof(Selected)); Raise(nameof(HasSelected)); Raise(nameof(BypassText)); Raise(nameof(BypassNote)); Raise(nameof(ConfigText)); Raise(nameof(ConfigStatus)); Raise(nameof(RuleCount));
    }

    // ---- rules ----
    public RuleRow? Selected { get => _selected; set { if (Set(ref _selected, value)) Raise(nameof(HasSelected)); } }
    public bool HasSelected => _selected is not null;
    public string RuleCount => $"Правил: {Rules.Count}. Сверху вниз до первого совпадения; своё правило встаёт после служебных";

    async Task AddRuleAsync()
    {
        var dlg = _dialogs(); if (dlg is null) return; var vm = new SimpleRuleVM();
        while (true)
        {
            if (!await dlg.Edit("Простое правило", vm, "Добавить")) return;
            try { var parsed = _cfg.AddSimple(vm.TargetValue, vm.Sites, vm.Ips, vm.Programs, vm.ExceptRussian && vm.CanExcept); _toast("Правило добавлено: " + parsed.Summary); _log("INFO", "routing", "Добавлено правило: " + parsed.Summary); return; }
            catch (ArgumentException e) { vm.Errors = e.Message; }   // the dialog opens again with the reasons written under the fields
        }
    }
    /// «Всегда через VPN» / «Всегда напрямую» of a program on the «Программы» page: one simple rule by the program's file name, after a confirmation (a new rule restarts the connection).
    public async Task AddProgramRuleAsync(string exe, string title, bool viaVpn)
    {
        var dlg = _dialogs(); if (dlg is null || exe.Length == 0) return;
        string where = viaVpn ? "всегда через VPN" : "всегда напрямую, мимо VPN";
        if (!await dlg.Confirm($"«{title}» {where}?", $"Добавится правило для {exe}. Соединение переподключится, чтобы правило заработало.", "Добавить")) return;
        try { var parsed = _cfg.AddSimple(viaVpn ? RouteDocument.ProxyTag : "direct", "", "", exe, false); _toast("Правило добавлено: " + parsed.Summary); _log("INFO", "routing", "Добавлено правило со страницы «Программы»: " + parsed.Summary); }
        catch (ArgumentException e) { _toast("Правило не добавлено: " + e.Message); }
    }
    async Task RemoveAsync()
    {
        var dlg = _dialogs(); if (dlg is null || _selected is null) return; var row = _selected;
        if (!await dlg.Confirm("Удалить правило?", row.Match + "  " + row.Action, "Удалить")) return; _cfg.RemoveRule(row.Index); _toast("Правило удалено");
    }
    void Move(int delta) { if (_selected is null) return; int to = _selected.Index + delta; _cfg.MoveRule(_selected.Index, delta); _post(() => Selected = Rules.FirstOrDefault(r => r.Index == to)); }

    // ---- the TUN bypass list ----
    public string BypassText { get => _bypass; set { if (Set(ref _bypass, value)) { var p = TunBypass.ParseAddresses(value); BypassNote = p.Errors.Count > 0 ? string.Join("\n", p.Errors) : TunBypass.Summary(p.Cidrs); } } }
    public string BypassNote { get => _bypassNote; private set => Set(ref _bypassNote, value); }
    async Task SaveBypassAsync()
    {
        var errors = _cfg.SetBypass(_bypass); if (errors.Count > 0) { BypassNote = string.Join("\n", errors); _toast("В списке есть ошибки"); return; }
        _toast("Список сохранён: эти адреса идут мимо туннеля"); await Task.CompletedTask;
    }

    // ---- the site checker ----
    public string CheckHost { get => _host; set => Set(ref _host, value); }
    public bool CheckTun { get => _tun; set => Set(ref _tun, value); }
    public string Verdict { get => _verdict; private set => Set(ref _verdict, value); }
    public bool Idle => !_busy;
    async Task CheckSiteAsync()
    {
        if (_host.Trim().Length == 0) { Verdict = "Введите адрес сайта"; return; } _busy = true; Raise(nameof(Idle)); Verdict = "Проверяю…";
        try
        {
            var (file, _, notice) = _cfg.Load(); if (file is null) { Verdict = notice; return; }
            var doc = Kvn.Slots.RegionLocked.Complete(file, out _); int own = OwnRule(file, doc);   // the check speaks of what the core gets, not only of the file
            var exe = Path.Combine(_paths.CoreDirectory, "sing-box.exe"); var host = _host.Trim(); var tun = _tun;
            var verdict = await Task.Run(() =>
            {
                using var matcher = new RuleSetMatcher(exe, _paths.RuntimeDirectory);
                return RouteExplain.Explain(doc, host, tun, matcher.Match, name => System.Net.Dns.GetHostAddresses(name).Select(a => a.ToString()).ToList());
            });
            Verdict = Describe(doc, verdict, tun, own);
        }
        finally { _busy = false; Raise(nameof(Idle)); }
    }
    /// The index of the one rule the app adds at launch (-1 = none): the numbers of the person's own rules after it are one less.
    static int OwnRule(JsonObject file, JsonObject doc) { var a = RoutingConfig.Rules(file); var b = RoutingConfig.Rules(doc); if (a.Count == b.Count) return -1; int i = 0; while (i < a.Count && JsonNode.DeepEquals(a[i], b[i])) i++; return i; }
    static string Describe(JsonObject doc, RouteVerdict v, bool tun, int own)
    {
        int Number(int i) => own >= 0 && i > own ? i : i + 1;
        var lines = new List<string>(); var where = v.Target switch { "reject" => "будет заблокирован", "direct" => "пойдёт напрямую", RouteDocument.ProxyTag => "пойдёт через VPN", var t => $"пойдёт через «{t}»" };
        lines.Add($"{v.Host}: {where}" + (v.RuleIndex is { } i ? i == own ? " (приложение само ведёт этот сервис через VPN: с российского адреса он не работает)" : $" (правило {Number(i)}: {Catalog.MatchSummary(RoutingConfig.Rules(doc)[i])})" : " (ни одно правило не сработало, действует «final»)"));
        if (v.Ips.Count > 0) lines.Add("Адреса: " + string.Join(", ", v.Ips.Take(4)));
        foreach (var m in v.Maybe) lines.Add($"Правило {Number(m.Index)} может сработать для других программ: {m.Reason}");
        lines.AddRange(v.Notes); lines.Add(tun ? "Режим: TUN" : "Режим: системный прокси"); return string.Join("\n", lines);
    }

    // ---- the raw editor ----
    public string ConfigText { get => _text; set { if (Set(ref _text, value)) { _textDirty = true; ConfigStatus = "Не сохранено"; } } }
    public string ConfigStatus { get => _textStatus; private set => Set(ref _textStatus, value); }
    async Task SaveTextAsync()
    {
        var error = _cfg.SaveText(_text); if (error.Length > 0) { ConfigStatus = error; _toast(error); return; }
        _textDirty = false; ConfigStatus = "Сохранено"; _toast("Конфиг сохранён"); await Task.CompletedTask;
    }
    async Task CheckTextAsync()
    {
        var (doc, error) = RouteDocument.Parse(_text); if (doc is null) { ConfigStatus = error; return; } ConfigStatus = "Проверяю ядром…";
        var (level, message) = await ConfigCheck.CheckTextAsync(Path.Combine(_paths.CoreDirectory, "sing-box.exe"), _text, _paths.RuntimeDirectory); ConfigStatus = message;
        _log(level == "error" ? "ERROR" : level == "warning" ? "WARN" : "INFO", "routing", message);
    }
    async Task ResetAsync()
    {
        var dlg = _dialogs(); if (dlg is null) return;
        if (!await dlg.Confirm("Вернуть стандартный конфиг?", "Весь конфиг sing-box станет таким, каким его поставляет приложение. Ваши правила и изменения пропадут.", "Вернуть")) return;
        _cfg.ResetToStock(); _toast("Стандартный конфиг возвращён");
    }
}
