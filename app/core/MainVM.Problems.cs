using System.Text;
using Kvn.Services.Problems;
using Kvn.Services.Reports;
namespace Kvn.Core;

/// One row of «Ошибки и предупреждения» on the Журнал page.
public sealed class ProblemRow(Problem p)
{
    public string Severity => ProblemCatalog.SeverityTitle(p.Severity); public string SeverityKey => p.Severity == ProblemSeverity.Warning ? "WARN" : "ERROR"; public string Title => p.Title; public string Text => p.Text; public string Shown => p.Text.Length <= 300 ? p.Text : p.Text[..300] + " …";
    public string Count => p.Count > 1 ? $"×{p.Count}" : ""; public string When => p.Last.Date == DateTime.Now.Date ? p.Last.ToString("HH:mm:ss") : p.Last.ToString("dd.MM HH:mm"); public string Hint => $"{p.Title} ({p.Code}), источник {p.Source}\nВпервые {p.First:dd.MM HH:mm}, в последний раз {p.Last:dd.MM HH:mm}, раз: {p.Count}\n\n{Shown}";
    public string Line => $"{p.Last:yyyy-MM-dd HH:mm:ss} {ProblemCatalog.SeverityTitle(p.Severity)} · {p.Title} ({p.Code}) ×{p.Count} [{p.Source}] {p.Text}";
}

/// Errors and warnings apart from the big journal, each with its type and severity (owner 2026-12-26 «чтобы сразу видеть»). The list lives over restarts (`ProblemJournal`); the same lines go to the service at once (`MainVM.Diagnostics.cs`).
public sealed partial class MainVM
{
    ProblemJournal? _problems; int _problemsNew; long _problemsShownAt, _problemsSavedAt; IReadOnlyList<ProblemRow> _problemRows = Array.Empty<ProblemRow>();
    ProblemJournal Problems => _problems ??= new ProblemJournal(_persist ? _paths.LogDirectory : null);
    public IReadOnlyList<ProblemRow> ProblemRows => _problemRows; public bool HasProblems => _problemRows.Count > 0; public bool NoProblems => !HasProblems; string _problemsSummary = ""; public string ProblemsSummary => _problemsSummary;
    public Cmd CopyProblemsCmd => new(() => { if (_problemRows.Count == 0) return; CopyRequested?.Invoke(string.Join(Environment.NewLine, Problems.Snapshot().Select(p => new ProblemRow(p).Line)) + $"{Environment.NewLine}{InstallCode} · Zapret KVN {Version}"); ShowToast("Список ошибок скопирован"); });
    public Cmd ClearProblemsCmd => new(() => { Problems.Clear(); Interlocked.Exchange(ref _problemsNew, 1); _problemsShownAt = 0; ShowProblems(); });

    void LoadProblems() { if (_persist) _ = Task.Run(() => { Problems.Load(); Interlocked.Exchange(ref _problemsNew, 1); _logWork = 1; }); }
    /// Any thread. True = it should go to the service at once.
    bool NoteProblem(DateTime at, ProblemKind problem, string errorKind, string source, string signed, string clean) { var urgent = Problems.Note(at, problem, errorKind, source, signed, clean, Version); Interlocked.Exchange(ref _problemsNew, 1); return urgent; }

    /// With the flush of the journal, on the window thread: the list is made anew at most once a second, the files are written at most every five seconds and never on this thread.
    void ShowProblems()
    {
        var now = Environment.TickCount64; if (_persist && now - _problemsSavedAt >= 5000 && Problems.Pending) { _problemsSavedAt = now; _ = Task.Run(Problems.Save); }
        if (Volatile.Read(ref _problemsNew) == 0) return; if (now - _problemsShownAt < 1000) { _logWork = 1; return; } _problemsShownAt = now; Interlocked.Exchange(ref _problemsNew, 0);
        var all = Problems.Snapshot(); _problemRows = all.Take(60).Select(p => new ProblemRow(p)).ToList(); int N(ProblemSeverity s) => all.Count(p => p.Severity == s);
        _problemsSummary = string.Join(" · ", new[] { (N(ProblemSeverity.Critical), "критичных"), (N(ProblemSeverity.Error), "ошибок"), (N(ProblemSeverity.Warning), "предупреждений") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item2}: {x.Item1}")); Raise(nameof(ProblemRows), nameof(HasProblems), nameof(NoProblems), nameof(ProblemsSummary));
    }

    /// Picture runs keep no journal: the lines of real journals, with their real words, make the list.
    public void ShowProblemsForShot()
    {
        foreach (var (level, source, text, times) in new[] { ("ERROR", "core", "Xray: процесс завершился (код 23) до готовности", 1), ("WARN", "xray", "ядро не приняло outbound __app_proxy_4c1f: запускаем без него (попытка 2)", 3), ("ERROR", "subs", "Подписка «Запасная»: Не удалось загрузить подписку. Сервер подписки не знает эту ссылку", 2), ("WARN", "ui", "интерфейс не отвечал 1240 мс; занят: окно: HistoryVM.Refresh (1180 мс на этом шаге)", 4), ("ERROR", "sing-box", "connection: open connection to example.com:443 using outbound/socks[proxy]: i/o timeout", 12), ("WARN", "окно", "медленно: список серверов в таблицу — 640 мс", 2) })
            for (int i = 0; i < times; i++) { NoteProblem(DateTime.Now, ProblemCatalog.Classify(level, source, text), "log", source, text, text); if (i == 0) Log(level, source, text); }
        _problemsShownAt = 0; ShowProblems();
    }
}
