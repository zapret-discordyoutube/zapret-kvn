using System.Diagnostics;
using System.Text;
using Kvn.Cores;
namespace Kvn.Zapret;

/// What winws2 should run: a preset and, maybe, the VPN-server rule. An empty preset means Zapret is off for sites: winws2 carries only the VPN-server rules.
/// `Pool` = rules for the other servers of the running pool: with them in place a switch inside the pool keeps winws2 (and the tunnel) running.
public sealed record ZapretPlan(string Preset, ServerRule? Rule = null, IReadOnlyList<ServerRule>? Pool = null)
{
    public IReadOnlyList<ServerRule> PoolRules => Pool ?? Array.Empty<ServerRule>();
    IEnumerable<ServerRule> Rules() => Rule is null ? Enumerable.Empty<ServerRule>() : new[] { Rule }.Concat(PoolRules);
    /// Some rule targets exactly this endpoint with this strategy.
    public bool CoversEndpoint(ServerEndpoint endpoint, Strategy strategy) => Rules().Any(r => r.Target.Endpoint.Equals(endpoint) && r.Strategy.Equals(strategy));
    /// A rule for this endpoint and strategy already holds all of its fresh IPs.
    public bool Covers(ResolvedEndpoint resolved, Strategy strategy) => Rules().Any(r => r.Target.Endpoint.Equals(resolved.Endpoint) && r.Strategy.Equals(strategy) && resolved.Ips.All(r.Target.Ips.Contains));
    public bool Equals(ZapretPlan? o) => o is not null && Preset == o.Preset && Equals(Rule, o.Rule) && PoolRules.SequenceEqual(o.PoolRules);
    public override int GetHashCode() => HashCode.Combine(Preset, Rule, PoolRules.Count);
}

/// The winws2 process: run exactly the requested plan, prove it, never block the UI. Port of `engines/zapret/manager.py`, as a task-based class: `ApplyAsync` returns when the process of
/// THAT plan is up (and has not died at once), `StopAsync` leaves no process. The process lives in a job object, so it dies with the app and WinDivert releases its handles.
public sealed class ZapretManager : IAsyncDisposable
{
    public static readonly TimeSpan ApplyTimeout = TimeSpan.FromSeconds(5), StartGrace = TimeSpan.FromMilliseconds(600), RetryPause = TimeSpan.FromMilliseconds(1500);
    const int BadArguments = 2;
    static readonly Dictionary<int, string> ExitHints = new() { [1] = "общая ошибка (другой экземпляр / не удалось открыть WinDivert)", [2] = "ошибка аргументов командной строки", [3] = "не удалось загрузить WinDivert драйвер (нужны права администратора)" };
    readonly string _dir; readonly SemaphoreSlim _gate = new(1, 1); readonly JobObject _job = new();
    Process? _process; ZapretPlan? _plan, _processPlan; List<string> _args = new(); readonly SecretRedactor _redactor = new(); TaskCompletionSource<int>? _exited;
    public string Exe => Path.Combine(_dir, "exe", "winws2.exe");
    public string LegacyExe => Path.Combine(_dir, "exe", "winws.exe");
    public ZapretManager(string zapretDirectory) { _dir = zapretDirectory; Presets = new Presets(zapretDirectory); }
    public Presets Presets { get; }

    public ZapretPlan? Plan => _plan;
    public bool Running { get { try { return _process is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }
    public bool IsApplied(ZapretPlan? plan = null) { plan ??= _plan; return plan is not null && Running && Equals(_processPlan, plan); }
    public IReadOnlyList<string> LastArguments => _args;

    public event Action<string>? LogLine;
    public event Action<string>? Error;
    /// The process died or was stopped and no plan is left.
    public event Action? Stopped;
    public event Action<ZapretPlan?>? PlanChanged;

    /// Kill winws.exe / winws2.exe left over by THIS installation (a crashed app, a previous run). Other copies of Zapret are never touched.
    public List<string> KillOrphans()
    {
        var killed = new List<string>();
        foreach (var (name, path) in new[] { ("winws2", Exe), ("winws", LegacyExe) })
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { if (string.Equals(p.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) { p.Kill(true); p.WaitForExit(3000); killed.Add(name + ".exe"); } }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { p.Dispose(); }
            }
        return killed;
    }

    /// winws processes of other folders (most often Zapret 2 GUI): two Zapret share one WinDivert driver and change the same packets differently, which in TUN mode can stop the traffic
    /// through the tunnel. The app does not manage foreign processes (each program removes only its own); this only finds them to warn the person.
    public List<(int Pid, string Path)> ForeignProcesses()
    {
        var own = new HashSet<string>(new[] { Exe, LegacyExe }.Select(p => Path.GetFullPath(p).ToLowerInvariant())); var found = new List<(int, string)>();
        foreach (var name in new[] { "winws", "winws2" })
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { string path = ""; try { path = p.MainModule?.FileName ?? ""; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } if (p.Id == Environment.ProcessId) continue; if (path.Length > 0 && own.Contains(Path.GetFullPath(path).ToLowerInvariant())) continue; found.Add((p.Id, path)); }
                finally { p.Dispose(); }
            }
        return found;
    }

    /// Runs `plan`; true = the process of exactly this plan is up. A request for the plan that already runs is free (no restart). On failure the reason goes to `Error`.
    public async Task<bool> ApplyAsync(ZapretPlan plan, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Equals(plan, _plan) && IsApplied(plan)) return true;
            _plan = plan;
            if (plan.Rule is not null) { LogLine?.Invoke($"[zapret] Правило для VPN-сервера: {plan.Rule.Describe()}"); if (plan.PoolRules.Count > 0) LogLine?.Invoke($"[zapret] Правило для остальных серверов набора: {plan.PoolRules.Count}"); }
            else if (_processPlan?.Rule is not null) LogLine?.Invoke("[zapret] Правило для VPН-сервера снято".Replace("VPН", "VPN"));
            PlanChanged?.Invoke(plan);
            await StopProcessAsync();   // WinDivert releases its handles only when the old process exits
            var killed = KillOrphans(); foreach (var n in killed) LogLine?.Invoke($"[zapret] Завершён сторонний процесс: {n}");
            if (killed.Count > 0) await Task.Delay(1000, ct);   // the driver's grace period

            if (!File.Exists(Exe)) return Fail($"winws2.exe не найден: {Exe}");
            var presetArgs = new List<string>();
            if (plan.Preset.Length > 0)
            {
                if (!File.Exists(Presets.PathOf(plan.Preset))) return Fail($"Пресет не найден: {plan.Preset}");
                var (kept, notes) = Command.DropMissingLists(Presets.Arguments(plan.Preset), n => File.Exists(Path.Combine(_dir, n))); presetArgs = kept;
                foreach (var note in notes) LogLine?.Invoke($"[zapret] Пресет {plan.Preset}: {note}");
            }
            var args = Command.BuildArguments(presetArgs, plan.Rule, plan.PoolRules, _dir, w => LogLine?.Invoke("[zapret] " + w));
            if (args.Count == 0) return Fail($"Пресет пустой: {plan.Preset}");

            // A start refused at once is tried once more: Windows may still be letting go of the packet driver of the previous copy (a restart of the program, an update, another Zapret), and with a server that has a rule the person would stay without the VPN (win10, 2026-12-26).
            for (bool again = false; ; again = true)
            {
                var psi = new ProcessStartInfo(Exe) { WorkingDirectory = _dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
                foreach (var a in args) psi.ArgumentList.Add(a);
                var process = new Process { StartInfo = psi, EnableRaisingEvents = true }; var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously); var tail = new List<string>();
                void OnData(object _, DataReceivedEventArgs e) { if (string.IsNullOrWhiteSpace(e.Data)) return; var line = e.Data.Trim(); lock (tail) { tail.Add(line); if (tail.Count > 40) tail.RemoveAt(0); } LogLine?.Invoke("[zapret] " + line); }
                process.OutputDataReceived += OnData; process.ErrorDataReceived += OnData;
                process.Exited += (_, _) => { try { exited.TrySetResult(process.ExitCode); } catch (InvalidOperationException) { exited.TrySetResult(-1); } };
                LogLine?.Invoke($"[zapret] Запуск: {(plan.Preset.Length > 0 ? plan.Preset : "только правило VPN-сервера")} ({args.Count} аргументов)");
                try { process.Start(); _job.Assign(process); process.BeginOutputReadLine(); process.BeginErrorReadLine(); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return Fail($"Не удалось запустить winws2.exe: {e.Message}"); }
                _process = process; _processPlan = plan; _args = args; _exited = exited;
                // "Started" is not "working": the process must live through a short grace (it exits at once on a refused driver or bad arguments).
                var done = await Task.WhenAny(exited.Task, Task.Delay(StartGrace, ct));
                if (done == exited.Task && !again && exited.Task.Result is not (0 or BadArguments or Kvn.Domain.SessionEnd.ExitCode))
                {
                    await Task.Delay(50, ct); string said; lock (tail) said = tail.LastOrDefault() ?? ""; _process = null; _processPlan = null; process.Dispose();
                    LogLine?.Invoke($"[zapret] winws2 сразу завершился (код {exited.Task.Result}{(ExitHints.TryGetValue(exited.Task.Result, out var why) ? ": " + why : "")}), пробую ещё раз{(said.Length > 0 ? ". Последняя строка: " + said : "")}");
                    await Task.Delay(RetryPause, ct); continue;
                }
                _ = WatchAsync(process, exited.Task, plan, tail);
                if (done == exited.Task) { await Task.Delay(50, ct); return false; }   // WatchAsync has reported the failure
                return true;
            }
        }
        finally { _gate.Release(); }
    }

    bool Fail(string message) { _plan = null; Error?.Invoke(message); PlanChanged?.Invoke(null); Stopped?.Invoke(); return false; }

    /// The process ended by itself (a requested stop detaches it first).
    async Task WatchAsync(Process process, Task<int> exit, ZapretPlan plan, List<string> tail)
    {
        var code = await exit; if (!ReferenceEquals(_process, process)) return;   // stopped on purpose
        _process = null; _processPlan = null; var args = _args; _args = new();
        ExitHints.TryGetValue(code, out var hint);
        if (code != 0) { if (hint is not null) LogLine?.Invoke($"[zapret] Код {code}: {hint}"); LogLine?.Invoke($"[zapret] Пресет: {plan.Preset}"); if (args.Count > 0) LogLine?.Invoke($"[zapret] Команда: winws2.exe {string.Join(" ", args.Take(6))}{(args.Count > 6 ? $" ... (+{args.Count - 6} аргументов)" : "")}"); bool silent; lock (tail) silent = tail.Count == 0; if (silent) LogLine?.Invoke("[zapret] Процесс не вывел ничего в stdout/stderr"); }
        var message = code != 0 && code != Kvn.Domain.SessionEnd.ExitCode ? $"winws2 завершился с кодом {code}" : "";
        _plan = null; if (message.Length > 0) Error?.Invoke(hint is not null ? $"{message} — {hint}" : message);
        PlanChanged?.Invoke(null); Stopped?.Invoke();
    }

    async Task StopProcessAsync()
    {
        var process = _process; _process = null; _processPlan = null; _args = new(); if (process is null) return;
        try { if (!process.HasExited) { process.Kill(true); await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(5000)); } } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }

    /// No winws2 at all.
    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try { bool had = _plan is not null || _process is not null; _plan = null; await StopProcessAsync(); if (had) { LogLine?.Invoke("[zapret] Остановлен"); PlanChanged?.Invoke(null); Stopped?.Invoke(); } }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync() { await StopAsync(); _job.Dispose(); }
}
