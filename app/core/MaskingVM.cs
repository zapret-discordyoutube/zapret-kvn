using System.Collections.ObjectModel;
using Kvn.Masking;
using Kvn.Services;
using static Kvn.Masking.Tester;
namespace Kvn.Core;

public sealed record ChoiceItem(string Id, string Title);

/// The dialog «Свои значения»: the whole global set as JSON, shared with Android.
public sealed class MaskingCustomVM : Obs
{
    string _text, _errors = "";
    public MaskingCustomVM(string text) { _text = text; }
    public string Text { get => _text; set => Set(ref _text, value); }
    public string Errors { get => _errors; set => Set(ref _errors, value); }
    public string Hint => "Все числа общего набора. Формат тот же, что в приложении для Android: набор можно перенести. Диапазоны пишутся строкой, например \"8-16\".";
}

/// One row of the result table of «Подбор».
public sealed class TuneRow : Obs
{
    readonly MaskingTuneRunner _runner; readonly Candidate _candidate; bool _kept;
    public TuneRow(MaskingTuneRunner runner, Ranked ranked, bool kept) { _runner = runner; _candidate = ranked.Candidate; Title = ranked.Candidate.Title; Reason = ranked.Reason; Kind = ranked.Verdict.Kind; _kept = kept; KeepCmd = new Cmd(_ => _runner.Keep(_candidate), _ => !_kept); }
    public string Title { get; } public string Reason { get; } public string Kind { get; }
    public string KeepText => _kept ? "Оставлен" : "Оставить"; public bool CanKeep => !_kept;
    public Cmd KeepCmd { get; }
}

/// The window of «Подбор»: the run's progress and the table of variants with «Оставить». Only shows the state of `MaskingTuneRunner`; the order, the pauses and the verdicts are decided by `Tester`.
public sealed class MaskingTuneVM : Obs
{
    readonly MaskingTuneRunner _runner; readonly Action<Action> _post; string _status = "";
    public ObservableCollection<TuneRow> Rows { get; } = new();
    public MaskingTuneVM(MaskingTuneRunner runner, Action<Action> post) { _runner = runner; _post = post; runner.StateChanged += s => _post(() => Render(s)); Render(runner.State); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool Running => _runner.Running;
    public static string StatusText(TuneState state) => state switch
    {
        TuneRunning r => $"{r.ServerName}: вариант {r.Candidate} из {r.Candidates} — «{r.Title}». VPN переподключается для каждого варианта, подбор занимает 1-3 минуты. Закрытие окна останавливает подбор и возвращает прежние настройки.",
        TuneDone d => $"{d.ServerName}: лучшие сверху. «Оставить» сохраняет вариант как выбор этого сервера.",
        TuneFailed f => f.Message,
        _ => "Запросы идут по одному, с паузами, к одному адресу. Сохранённые настройки не меняются, пока вы не нажмёте «Оставить».",
    };
    void Render(TuneState state)
    {
        Status = StatusText(state); Raise(nameof(Running)); Rows.Clear();
        if (state is TuneDone done) foreach (var r in done.Ranked) Rows.Add(new TuneRow(_runner, r, r.Candidate.Id == done.Kept));
    }
}

/// «Маскировка»: what the page shows and writes (the global set); decisions are in `Kvn.Masking`. A change while the VPN runs restarts it (see MainVM).
public sealed class MaskingVM : Obs
{
    readonly Settings _cfg; readonly Func<IDialogs?> _dialogs; readonly Action<string> _toast; readonly Func<Task> _tune;
    public ObservableCollection<ChoiceItem> WgChoices { get; } = new(); public ObservableCollection<ChoiceItem> XmuxChoices { get; } = new(); public ObservableCollection<ChoiceItem> DesyncChoices { get; } = new();
    public Cmd EditCustomCmd { get; } public Cmd TuneCmd { get; }

    public MaskingVM(Settings cfg, Func<IDialogs?> dialogs, Action<string> toast, Func<Task> tune)
    {
        _cfg = cfg; _dialogs = dialogs; _toast = toast; _tune = tune;
        EditCustomCmd = Cmd.Async(EditCustomAsync, e => toast("Ошибка: " + e.Message)); TuneCmd = Cmd.Async(tune, e => toast("Ошибка: " + e.Message));
        Fill(WgChoices, Choices.WireGuardChoices, Choices.WireGuardChoice(Now.Global)); Fill(XmuxChoices, Choices.XmuxChoices, Choices.XmuxChoice(Now.Global)); Fill(DesyncChoices, Choices.DesyncChoices, Choices.DesyncChoice(Now.Global));
        cfg.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Settings.MaskingDocument)) Refresh(); };
    }

    MaskingSettings Now => _cfg.MaskingValue();
    static void Fill(ObservableCollection<ChoiceItem> list, (string Id, string Title)[] choices, string current)
    {
        bool want = current == Choices.CustomId, has = list.Any(i => i.Id == Choices.CustomId);
        if (list.Count == 0) foreach (var (id, title) in choices) list.Add(new ChoiceItem(id, title));
        if (want && !has) list.Add(new ChoiceItem(Choices.CustomId, Choices.CustomTitle)); else if (!want && has) list.Remove(list.First(i => i.Id == Choices.CustomId));
    }
    void Refresh()
    {
        var g = Now.Global; Fill(WgChoices, Choices.WireGuardChoices, Choices.WireGuardChoice(g)); Fill(XmuxChoices, Choices.XmuxChoices, Choices.XmuxChoice(g)); Fill(DesyncChoices, Choices.DesyncChoices, Choices.DesyncChoice(g));
        Raise(nameof(Enabled), nameof(WgChoice), nameof(Mux), nameof(XmuxChoice), nameof(XrayFragment), nameof(SingboxFragment), nameof(DesyncChoice), nameof(Summary));
    }

    public bool Enabled { get => Now.Enabled; set { if (value != Now.Enabled) _cfg.SetMasking(Now with { Enabled = value }); } }
    public string WgChoice { get => Choices.WireGuardChoice(Now.Global); set { if (value is not null && value != WgChoice) Compose(wg: value); } }
    public bool Mux { get => Choices.MuxOn(Now.Global); set { if (value != Mux) Compose(mux: value); } }
    public string XmuxChoice { get => Choices.XmuxChoice(Now.Global); set { if (value is not null && value != XmuxChoice) Compose(xmux: value); } }
    public bool XrayFragment { get => Choices.XrayFragmentOn(Now.Global); set { if (value != XrayFragment) Compose(xrayFragment: value); } }
    public bool SingboxFragment { get => Choices.SingboxFragmentOn(Now.Global); set { if (value != SingboxFragment) Compose(singboxFragment: value); } }
    public string DesyncChoice { get => Choices.DesyncChoice(Now.Global); set { if (value is not null && value != DesyncChoice) Compose(desync: value); } }

    void Compose(string? wg = null, bool? mux = null, string? xmux = null, bool? xrayFragment = null, bool? singboxFragment = null, string? desync = null)
    {
        var s = Now; var g = s.Global;
        var composed = Choices.ComposeGlobal(g, wg ?? Choices.WireGuardChoice(g), mux ?? Choices.MuxOn(g), xmux ?? Choices.XmuxChoice(g), xrayFragment ?? Choices.XrayFragmentOn(g), singboxFragment ?? Choices.SingboxFragmentOn(g), desync ?? Choices.DesyncChoice(g));
        _cfg.SetMasking(s with { GlobalMasking = composed });
    }

    /// One line for the page: what is on, so the person sees the effect of the switches without opening the log.
    public string Summary
    {
        get
        {
            var s = Now; if (!s.Enabled) return "Выключена: соединение с сервером как раньше.";
            var parts = new List<string>(); var g = s.Global;
            if (Choices.WireGuardChoice(g) != Choices.NoneId) parts.Add("WireGuard"); if (Choices.MuxOn(g)) parts.Add("mux"); if (Choices.XmuxChoice(g) != Choices.NoneId) parts.Add("XHTTP"); if (Choices.XrayFragmentOn(g)) parts.Add("фрагментация Xray");
            if (Choices.SingboxFragmentOn(g)) parts.Add("фрагментация sing-box"); if (Choices.DesyncChoice(g) != Choices.NoneId) parts.Add("пакеты-обманки");
            var own = s.Overrides.Count; var text = parts.Count == 0 ? "Включена, но ничего не выбрано" : "Включено: " + string.Join(", ", parts);
            return own > 0 ? $"{text}. Свой выбор у серверов: {own}." : text + ".";
        }
    }

    async Task EditCustomAsync()
    {
        var dlg = _dialogs(); if (dlg is null) return; var vm = new MaskingCustomVM(Custom.Text(Now.Global));
        while (true)
        {
            if (!await dlg.Edit("Свои значения маскировки", vm, "Сохранить")) return;
            var (masking, problems) = Custom.Parse(vm.Text);
            if (problems.Count > 0) { vm.Errors = string.Join("\n", problems); continue; }   // a set with an error is never saved
            _cfg.SetMasking(Now with { GlobalMasking = masking }); _toast("Значения маскировки сохранены"); return;
        }
    }
}
