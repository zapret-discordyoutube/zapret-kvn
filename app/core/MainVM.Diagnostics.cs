using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Kvn.Services;
using Kvn.Services.Reports;
using Kvn.Services.Diagnostics;
using Kvn.Services.Problems;
namespace Kvn.Core;

/// The install's short code shown everywhere, the «Отправить диагностику» button with its ten-minute live tail, and the automatic triggers (memory far over normal, a frozen window,
/// repeated failures, a crash) — owner 2026-12-07 17:41-17:42; contract docs/design/diagnostics-upload.md. The upload is off until the intake answers (`DiagnosticsUpload.Enabled`);
/// the code is shown from the start, so a photo already identifies the install.
public sealed partial class MainVM
{
    DiagnosticsUpload? _upload;
    DiagnosticsUpload Upload => _upload ??= new DiagnosticsUpload((body, ct) => _reporter.SendDiagnosticsPartAsync(body, ct), () => _reporter.InstallId(), "windows", Version,
        Kvn.Services.Updates.UpdateSettings.ReadChannel(AppContext.BaseDirectory), Path.Combine(_paths.DataDirectory, "client-reports", "diagnostics-limits.json"), m => Log("INFO", "diag", m));

    /// «KVN-3F9A-C21B-7E04»: on the Settings page, on the Журнал page next to the button, on every failure notice.
    public string InstallCode => DiagnosticsUpload.ShortCode(_reporter.InstallId());
    public string InstallCodeLine => $"Код установки: {InstallCode}";
    public Cmd CopyInstallCodeCmd => new(() => { CopyRequested?.Invoke($"{InstallCode} ({_reporter.InstallId()})"); ShowToast("Код установки скопирован: " + InstallCode); });
    public bool UploadEnabled => DiagnosticsUpload.Enabled;
    /// Picture runs only: the switch was turned on after the page was built.
    public void Raise_UploadEnabledForShot() => Raise(nameof(UploadEnabled));
    bool _uploading; string _uploadNote = "";
    public bool Uploading { get => _uploading; private set { if (Set(ref _uploading, value)) Raise(nameof(UploadButtonText)); } }
    public string UploadButtonText => _uploading ? "Отправляем…" : "Отправить диагностику";
    public string UploadNote { get => _uploadNote; private set { if (Set(ref _uploadNote, value)) Raise(nameof(HasUploadNote)); } }
    public bool HasUploadNote => _uploadNote.Length > 0;
    public string UploadHint => "Отправится журнал программы и её состояние: ключи и пароли скрыты, но в журнале видны сайты, к которым шли подключения. Ещё 10 минут после нажатия программа досылает новые строки журнала.";

    // ---- the live tail: the journal lines written after the press, redacted like the journal file ----
    readonly ConcurrentQueue<string> _liveLines = new(); long _liveUntilMs;
    // ---- error signatures (app_error schema 2, docs/design/errors-and-auto-logs-v2.md; owner 2026-12-21): every WARN/ERROR line and every crash, grouped per 15 minutes, kept on disk, sent with the reports ----
    ErrorCollector? _errors; Timer? _errorTimer; readonly object _errorGate = new(); int _urgentSoon;
    /// A new error goes in about ten seconds with everything gathered by then (owner 2026-12-26: «приложение должно сразу отправлять отчёт»), repeats wait for the window; the spread keeps a common outage from bringing every install in one second.
    void SendErrorsSoon() { if (Interlocked.Exchange(ref _urgentSoon, 1) == 0) _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(8 + Random.Shared.NextDouble() * 6)); Interlocked.Exchange(ref _urgentSoon, 0); TakeErrors(); }); }
    void NoteErrorLine(DateTime at, string level, string source, string text)
    {
        if (!_persist || level is not ("WARN" or "ERROR") || ErrorSignatures.Reminder(source, text)) return;
        try
        {
            var clean = LogRedactor.Shared.Registry.Redact(text);
            lock (_errorGate) { _errors ??= new ErrorCollector(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); _errorTimer ??= new Timer(_ => TakeErrors(), null, ErrorSignatures.Window, ErrorSignatures.Window); }
            var (kind, signed) = ErrorSignatures.Classify(source, clean); var problem = ProblemCatalog.Classify(level, source, clean);
            _errors.Note(kind, source, level, "", null, signed, $"{at:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {source,-8} {clean}", problem.Code, ProblemCatalog.SeverityCode(problem.Severity)); if (NoteProblem(at, problem, kind, source, signed, clean)) SendErrorsSoon();
        }
        catch (Exception) { }   // the journal of errors must never become an error of its own
    }
    void NoteErrorException(AppError e)
    {
        if (!_persist || e.Step != AppErrors.StepCrash) return;
        var problem = ProblemCatalog.ExceptionOf(e.Survived); var severity = ProblemCatalog.SeverityCode(problem.Severity); var (source, type, sample) = AppErrors.SignatureOf(e); ErrorCollector New() => new(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        try
        {
            NoteProblem(DateTime.Now, problem, "exception", source, type, sample);
            if (e.Version.Length > 0 && e.Version != Version) { var past = New(); past.Note("exception", source, "ERROR", type, e.FramesOrEmpty, type, sample, problem.Code, severity); Problems.Save(); _reporter.OnErrorGroups(past.Take(), e.Version); return; }   // it happened before an update: a window of its own, under the version that failed
            lock (_errorGate) _errors ??= New(); _errors.Note("exception", source, "ERROR", type, e.FramesOrEmpty, type, sample, problem.Code, severity); Problems.Save(); TakeErrors();   // a crash may end the process: its window goes to disk at once
        }
        catch (Exception) { }
    }
    void TakeErrors() { try { var groups = _errors?.Take(); if (groups is { Count: > 0 }) _reporter.OnErrorGroups(groups); } catch (Exception) { } }

    void NoteLiveLine(DateTime at, string level, string source, string text)
    {
        NoteErrorLine(at, level, source, text); if (level == "ERROR" && source == "core") NoteEngineDied(text);
        if (Environment.TickCount64 > Interlocked.Read(ref _liveUntilMs) || _liveLines.Count > 20000) return;
        _liveLines.Enqueue($"{at:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {source,-8} {LogRedactor.Shared.Registry.Redact(text)}");
    }
    /// Picture runs (KVN_SHOT_DIAG) keep no journal, so their log lines never reach the live tail: the harness feeds it here to prove the live parts.
    public void LiveLineForShot(string text) => NoteLiveLine(DateTime.Now, "INFO", "diagtest", text);
    IReadOnlyList<string> TakeLiveLines() { var list = new List<string>(); while (_liveLines.TryDequeue(out var l)) list.Add(l); return list; }

    public Cmd SendDiagnosticsUploadCmd => Cmd.Async(SendDiagnosticsUploadAsync, e => { Uploading = false; UploadNote = "Не отправилось: " + e.Message; });
    async Task SendDiagnosticsUploadAsync()
    {
        if (_uploading) return; Uploading = true; UploadNote = "";
        try
        {
            var summary = BuildDiagnosticsSummary(automatic: false); var tail = await Task.Run(ReadJournalTail);
            Interlocked.Exchange(ref _liveUntilMs, Environment.TickCount64 + (long)DiagnosticsUpload.LiveFor.TotalMilliseconds + 5000); while (_liveLines.TryDequeue(out _)) { }
            var result = await Upload.SendButtonAsync(summary, tail, TakeLiveLines);
            UploadNote = result.Sent ? $"{result.Message}. Ещё 10 минут досылаются новые строки журнала." : result.Message; ShowToast(result.Sent ? result.Message : "Диагностика не отправлена: " + result.Message);
            if (!result.Sent) Interlocked.Exchange(ref _liveUntilMs, 0);
        }
        finally { Uploading = false; }
    }

    /// The journal tail for the button: the two journal files (already redacted line by line by the writer), oldest first; the uploader keeps the newest 3.75 MB.
    List<string> ReadJournalTail()
    {
        Journal.FlushAndWait(TimeSpan.FromSeconds(3)); var lines = new List<string>();
        foreach (var name in new[] { "app.1.log", "app.log" })
        {
            var f = Path.Combine(_paths.LogDirectory, name);
            try { if (File.Exists(f)) using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(fs)) { string? l; while ((l = r.ReadLine()) is not null) lines.Add(l); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return lines;
    }

    // ---- what the summary carries (structured; automatic uploads are cleaned of addresses by the uploader and carry no log) ----
    readonly ConcurrentQueue<(DateTime At, int Ms, string Where)> _stalls = new(); readonly ConcurrentQueue<(DateTime At, int PrivateMb)> _memory = new(); readonly ConcurrentQueue<DateTime> _failedAttempts = new();
    int _memoryFloorMb = int.MaxValue;

    JsonObject BuildDiagnosticsSummary(bool automatic)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess(); var gc = GC.GetGCMemoryInfo();
        var memory = new JsonObject
        {
            ["private_mb"] = self.PrivateMemorySize64 / 1048576, ["working_set_mb"] = self.WorkingSet64 / 1048576, ["managed_heap_mb"] = GC.GetTotalMemory(false) / 1048576,
            ["loh_mb"] = gc.GenerationInfo.Length > 3 ? gc.GenerationInfo[3].SizeAfterBytes / 1048576 : 0, ["gc"] = new JsonArray(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)),
            ["threads"] = self.Threads.Count, ["handles"] = self.HandleCount,
            ["history"] = new JsonArray(_memory.TakeLast(60).Select(m => (JsonNode?)new JsonObject { ["t"] = m.At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture), ["private_mb"] = m.PrivateMb }).ToArray()),
        };
        var state = new JsonObject
        {
            ["connection"] = State.ToString().ToLowerInvariant(), ["mode"] = Cfg.Tun ? "tun" : "proxy", ["core"] = CurrentCore, ["window"] = WindowVisible ? "shown" : "hidden",
            ["uptime_s"] = State == ConnState.On ? (int)(DateTime.Now - _since).TotalSeconds : 0, ["servers"] = _lib.State.Servers.Count, ["subscriptions"] = _lib.State.Subscriptions.Count,
        };
        var stalls = new JsonArray(_stalls.TakeLast(10).Select(s => (JsonNode?)new JsonObject { ["t"] = s.At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture), ["ms"] = s.Ms, ["where"] = s.Where }).ToArray());
        var failures = new JsonArray(_conn.ErrorJournal.Snapshot().TakeLast(10).Select(r => (JsonNode?)new JsonObject { ["t"] = r.LastSeen, ["code"] = r.Failure.Code, ["stage"] = r.Failure.Stage, ["core"] = r.Failure.Component, ["count"] = r.Occurrences }).ToArray());
        var settings = new JsonObject { ["tun"] = Cfg.Tun, ["system_proxy"] = Cfg.SystemProxy, ["proxy_env"] = Cfg.ProxyEnv, ["auto_connect"] = Cfg.AutoConnect, ["auto_switch"] = Cfg.AutoSwitch, ["self_ping"] = Cfg.SelfPing, ["passive_rtt"] = Cfg.PassiveRtt, ["server_family"] = Cfg.ServerFamilyMode, ["detailed_log"] = Cfg.DetailedLog };
        var summary = new JsonObject { ["state"] = state, ["memory"] = memory, ["stalls"] = stalls, ["failures"] = failures, ["settings"] = settings, ["routing"] = _slots.Facts() };
        if (!automatic) summary["recent"] = new JsonArray(_logs.TakeLast(40).Select(l => (JsonNode?)$"{l.Time} {l.Level} {l.Source}: {LogRedactor.Shared.Registry.Redact(l.Text)}").ToArray());
        return summary;
    }

    // ---- automatic triggers ----
    public const int MemoryTriggerMb = 1500, FrozenTriggerMs = 8000, FailuresTrigger = 5; public static readonly TimeSpan FailuresWindow = TimeSpan.FromMinutes(10);

    /// Once a minute (the perf summary): the private memory; far over normal (above 1.5 GB and three times the lowest of this run) sends the memory summary once a day.
    public void NoteMemory(int privateMb)
    {
        _memory.Enqueue((DateTime.Now, privateMb)); while (_memory.Count > 120) _memory.TryDequeue(out _);
        if (privateMb > 0 && privateMb < _memoryFloorMb) _memoryFloorMb = privateMb;
        if (privateMb >= MemoryTriggerMb && privateMb >= 3 * Math.Max(100, _memoryFloorMb)) Automatic("memory", new JsonObject { ["private_mb"] = privateMb, ["threshold_mb"] = MemoryTriggerMb, ["floor_mb"] = _memoryFloorMb });
    }

    /// A stall line of the window watchdog («интерфейс не отвечал N мс … окно было в …»): kept for the summary; eight seconds and more sends the frozen-window summary once a day.
    void NoteStall(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"не отвечал (\d+) мс"); if (!m.Success) return; int ms = int.Parse(m.Groups[1].Value);
        var where = System.Text.RegularExpressions.Regex.Match(text, @"окно было в \(снимков \d+\): ([^;]+)"); var place = where.Success ? where.Groups[1].Value.Trim() : "вне отслеживаемых операций";
        _stalls.Enqueue((DateTime.Now, ms, place)); while (_stalls.Count > 30) _stalls.TryDequeue(out _);
        if (ms >= FrozenTriggerMs) _post(() => Automatic("frozen", new JsonObject { ["stall_ms"] = ms }));
    }

    /// A connection attempt that failed: five within ten minutes sends the failures summary once a day.
    void NoteAttemptFailed()
    {
        var now = DateTime.UtcNow; _failedAttempts.Enqueue(now); while (_failedAttempts.TryPeek(out var first) && now - first > FailuresWindow) _failedAttempts.TryDequeue(out _);
        if (_failedAttempts.Count >= FailuresTrigger) _post(() => Automatic("failures", new JsonObject { ["failures"] = _failedAttempts.Count, ["minutes"] = (int)FailuresWindow.TotalMinutes }));
    }

    /// A crash about to end the process: one cleaned summary, waited for at most three seconds.
    public void SendCrashSummary(Exception e)
    {
        if (!_persist) return;
        try
        {
            var summary = BuildDiagnosticsSummary(automatic: true); summary["crash"] = new JsonObject { ["code"] = e.GetType().Name, ["frames"] = new JsonArray(AppErrors.FramesOf(AppErrors.Innermost(e)).Take(16).Select(f => (JsonNode?)f).ToArray()) };
            Upload.SendAutomaticAsync("crash", summary, DiagnosticsUpload.AutomaticCarriesLog ? RunJournal() : null, DiagnosticsUpload.CrashJournalBytes).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception) { }
    }

    /// The journal of THIS run (contract v2): the journal files from the start of the process on, compacted (JournalCompactor); what is still queued is written first. Runs off the window thread, so it must not touch the lists the window shows (until 1.0.5 it called FlushLogs, which changed them: InvalidOperationException in FlushLogs on 4 PCs). Never throws: no journal, no lines.
    List<string> RunJournal()
    {
        try
        {
            Journal.FlushAndWait(TimeSpan.FromSeconds(2)); DateTime started; using (var self = System.Diagnostics.Process.GetCurrentProcess()) started = self.StartTime;
            var lines = new List<string>(); var stamp = started.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var name in new[] { "app.1.log", "app.log" })
            {
                var f = Path.Combine(_paths.LogDirectory, name); if (!File.Exists(f)) continue;
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var reader = new StreamReader(s);
                string? l; while ((l = reader.ReadLine()) is not null) if (l.Length >= 19 && string.CompareOrdinal(l, 0, stamp, 0, 19) >= 0) lines.Add(l);
            }
            return JournalCompactor.Compact(lines);
        }
        catch (Exception) { return new List<string>(); }
    }

    /// A core that ended by itself while connected (ConnectionSession: «… неожиданно завершился (код N)»): the journal of the run goes with the «engine» trigger (contract v2).
    void NoteEngineDied(string text) { var m = System.Text.RegularExpressions.Regex.Match(text, @"^(\S+) неожиданно завершился \(код (-?\d+)\)"); if (m.Success) _post(() => Automatic("engine", new JsonObject { ["core"] = m.Groups[1].Value, ["exit_code"] = long.Parse(m.Groups[2].Value) })); }

    /// The per-minute summary saw one thread of the app above 80 % of a core for five minutes in a row (2026-12-21: one sat at 100 % for 32 min on the owner's PC and nobody could say which): the journal and the thread's priority go with the «cpu» trigger.
    int _busyMinutes;
    public void NoteBusiestThread(double percent, int threadId, int priority, string page)
    {
        _busyMinutes = percent >= 80 ? _busyMinutes + 1 : 0; if (_busyMinutes != 5) return;
        _post(() => { Log("WARN", "perf", $"поток №{threadId} (приоритет {priority}) занят на {percent:0} % ядра уже 5 минут подряд; страница: {page}"); Automatic("cpu", new JsonObject { ["percent"] = (int)percent, ["priority"] = priority, ["page"] = page, ["minutes"] = 5 }); });
    }

    void Automatic(string trigger, JsonObject detail)
    {
        Log("WARN", "diag", $"сработал автоматический сбор диагностики «{trigger}»: {detail.ToJsonString()}{(DiagnosticsUpload.Enabled ? "" : " (отправка на сервер пока выключена)")}");
        if (!DiagnosticsUpload.Enabled || !_persist) return;   // a test or picture run never sends on its own (the button, pressed on purpose, still does)
        var summary = BuildDiagnosticsSummary(automatic: true); summary["trigger_detail"] = detail;
        _ = Task.Run(async () => { var r = await Upload.SendAutomaticAsync(trigger, summary, DiagnosticsUpload.AutomaticCarriesLog ? RunJournal() : null); _post(() => Log("INFO", "diag", r.Sent ? $"автоматическая диагностика «{trigger}» отправлена · {r.Code}" : $"автоматическая диагностика «{trigger}» не отправлена: {r.Message}")); });
    }

    // ---- the silent update (owner 2026-12-07 19:42: «we need to update the app silently, preferably even if there is traffic», «the update is fast») ----
    // An app that runs for days never reached «the next start», so a user stayed on 0.9.18 with the memory leak fixed in 0.9.21. Now: an update downloaded and checked at least 30 minutes ago,
    // the window hidden: restart into it in the tray (and connect again when the VPN was on). A quiet moment (no traffic for two minutes) is preferred for up to another 30 minutes, then it
    // goes anyway. Never while the window is open: the person may be in the middle of something.
    // KVN_SILENT_UPDATE_SECONDS shortens the three waits for the self-update proof on win10 (tools/win10_silent_update.ps1); the app in the field never sets it
    static readonly double SilentScale = double.TryParse(Environment.GetEnvironmentVariable("KVN_SILENT_UPDATE_SECONDS"), out var sec) && sec > 0 ? sec / 1800.0 : 1.0;
    public static readonly TimeSpan SilentUpdateAfter = TimeSpan.FromMinutes(30 * SilentScale), QuietFor = TimeSpan.FromMinutes(2 * SilentScale);
    Timer? _silentTimer; DateTime _lastBusy = DateTime.UtcNow;
    void StartSilentUpdates() { var every = TimeSpan.FromSeconds(Math.Clamp(60 * SilentScale, 5, 60)); _silentTimer ??= new Timer(_ => _post(CheckSilentUpdate), null, every, every); }
    void CheckSilentUpdate()
    {
        if (_down + _up >= 0.05) _lastBusy = DateTime.UtcNow;
        if (!_persist || !Cfg.AutoUpdate || !Updates.Staged || Updates.StagedAt is not { } at || WindowVisible) return;
        var now = DateTime.UtcNow; if (now - at < SilentUpdateAfter) return;
        // Owner 2026-12-31: a live connection is never cut by us. Until 1.0.41 the update came an hour after it was ready whatever went through the VPN, and a thin call (under 6 KB/s) passed for silence.
        bool quiet = now - _lastBusy >= QuietFor && (State != ConnState.On || _sup.Quiet); if (!quiet) return;
        bool reconnect = State == ConnState.On;
        Log("INFO", "update", $"тихое обновление до {Updates.StagedVersion}: окно скрыто, трафика нет; перезапуск в трей{(reconnect ? " с переподключением" : "")}");
        Journal.FlushAndWait(TimeSpan.FromSeconds(2)); Updates.RestartSilently(reconnect);
    }
}
