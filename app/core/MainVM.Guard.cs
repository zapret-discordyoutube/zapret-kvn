using Kvn.Services.Reports;
namespace Kvn.Core;

/// The start guard of the running program (StartGuard has the rules) and what happens to an error of the window.
public sealed partial class MainVM
{
    StartGuard.State? _guard; Timer? _guardTimer; int _guardSeconds; readonly WindowFaults _faults = new();
    string GuardFile => Path.Combine(_paths.DataDirectory, "start-guard.json");
    /// This start is a simple one: nothing animates and no page is built ahead.
    public bool SimpleStart { get; private set; } = Environment.GetEnvironmentVariable("KVN_SIMPLE_START") == "1";

    /// Called by the window before it makes its first page.
    public void BeginStart()
    {
        if (!_persist) return;
        var state = _guard = StartGuard.Begin(StartGuard.Read(GuardFile), Version); StartGuard.Write(GuardFile, state); SimpleStart |= state.Simple;
        if (SimpleStart) { Log("WARN", "app", $"Прошлый запуск этой версии закрылся с ошибкой (таких запусков: {state.Fails}): картинка на «Главной» упрощена, страницы не готовятся заранее"); _post(() => ShowToast("Прошлый запуск закрылся с ошибкой. Картинка на «Главной» пока без анимации")); }
        const int step = 5; _guardTimer = new Timer(_ => { if (WindowVisible && Interlocked.Add(ref _guardSeconds, step) >= StartGuard.Proof.TotalSeconds) CloseGuard(StartGuard.Lived); }, null, step * 1000, step * 1000);
    }
    void CloseGuard(Func<StartGuard.State, StartGuard.State> how)
    {
        lock (_faults) { if (_guard is not { Open: true } s) return; _guard = how(s); StartGuard.Write(GuardFile, _guard); }
        _guardTimer?.Dispose();
    }

    /// The window framework reports an exception of a handler, a timer or a binding. True: it is written down and the program goes on. False: errors come in a flood, the program has to end (what it needs is already done here).
    public bool NoteWindowError(Exception e)
    {
        if (_faults.GoOn(DateTime.UtcNow))
        {
            AppErrors.NoteCrash(e, survived: true, window: true); Kvn.Domain.Tracing.Write("ERROR", "app", "ошибка окна, программа работает дальше: " + Flat(e)); return true;
        }
        try { Kvn.Domain.Tracing.Write("ERROR", "app", "ошибки окна идут подряд, программа закрывается: " + Flat(e)); if (_persist) Journal.FlushAndWait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        AppErrors.NoteCrash(e); try { _conn.ReleaseProxyForSessionEnd(); } catch (Exception) { }
        SendCrashSummary(e); return false;
    }
    static string Flat(Exception e) => string.Join(" | ", e.ToString().Split('\n').Take(24).Select(l => l.Trim()));

    /// A crash of an earlier run inside native code, told by Windows (NativeCrashes): one line in the journal and one app error each.
    void TellNativeCrashes()
    {
        if (!_persist || Environment.ProcessPath is not { } exe) return;
        foreach (var c in NativeCrashes.TakeNew(Path.Combine(_paths.DataDirectory, "client-reports", "native-crash-seen.txt"), exe, DateTimeOffset.UtcNow))
        {
            Kvn.Domain.Tracing.Write("ERROR", "app", $"прошлый запуск упал {c.At.ToLocalTime():dd.MM HH:mm:ss}, версия {c.Version}: модуль {c.Module} {c.ModuleVersion}, код {c.Exception}, место {c.Offset}");
            AppErrors.Note(new AppError(AppErrors.StepCrash, c.Code, Version: c.AppVersion));
        }
    }
}
