using System.Text.Json.Nodes;
namespace Kvn.Services.Updates;

/// What the program tells the server about itself in each question: one word about the window (`window`, `tray`, `fullscreen`), whether the connection is on, and the screen code.
public sealed record WatchActivity(string Act, bool Connected, string Screen);

/// The long question to the statistics and update server: «I am on version X: is there a newer one?». The server keeps the question open until a newer version comes out (up to about four and a half minutes), so the update arrives in minutes and the site can count the programs that are on the line (`/api/zapret/kvn/wait`).
/// A port of `release_watch.py` of the old app, with the same words to the server, so the new app (channel `dev` or `stable`) is counted on the site as the old one is. An answer carries only a version number: where to download from and the checksum the program still learns from the signed list, so a false answer cannot install anything.
/// With each question go: the channel, the version, `busy` (a game on the screen: the server may not hand out the update), the activity (`act`, `run`, `scr`), the ticket of the queue, and, once after an update, its report (`prev`/`took`/`via`/`dl` or `fail`/`why`). No addresses, names or settings.
public sealed class ReleaseWatcher
{
    public const string WaitUrl = "https://git.zapret.moe/api/zapret/kvn/wait";
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15), ReadTimeout = TimeSpan.FromSeconds(330), QuickAnswer = TimeSpan.FromSeconds(20), QuickAnswerPause = TimeSpan.FromSeconds(120), FirstFailurePause = TimeSpan.FromSeconds(60), MaxFailurePause = TimeSpan.FromMinutes(3), DisabledRecheck = TimeSpan.FromSeconds(60), Warmup = TimeSpan.FromSeconds(120);
    public const int BusyHoldSeconds = 15, WarmupHoldSeconds = 45;

    /// Pause after `failures` unsuccessful questions in a row: 60 s, 120 s, then 180 s (the exponent is capped: two days without a server must not overflow).
    public static TimeSpan FailurePause(int failures) => TimeSpan.FromSeconds(Math.Min(FirstFailurePause.TotalSeconds * Math.Pow(2, Math.Min(Math.Max(failures - 1, 0), 8)), MaxFailurePause.TotalSeconds));

    public delegate Task<JsonObject> Ask(string url, TimeSpan timeout, CancellationToken ct);
    readonly string _channel; string _known; readonly Ask _ask; readonly Func<bool> _enabled, _busy; readonly Func<WatchActivity?> _activity; readonly Func<IReadOnlyDictionary<string, string>> _report; readonly Action<IReadOnlyDictionary<string, string>> _delivered;
    readonly Action<string> _onRelease, _onQueued, _log; readonly Func<TimeSpan> _clock; readonly Func<TimeSpan, CancellationToken, Task> _delay;
    int _ticket; string _queued = "", _held = ""; TimeSpan? _startedAt; bool _probed;
    /// null: not known yet (the first question is on its way); true: the server keeps the queue for this program.
    public bool? Reachable { get; private set; }
    public string KnownVersion => _known;

    public ReleaseWatcher(string channel, string current, Ask ask, Func<bool> enabled, Func<bool> busy, Func<WatchActivity?> activity, Func<IReadOnlyDictionary<string, string>> pendingReport, Action<IReadOnlyDictionary<string, string>> delivered,
        Action<string> onRelease, Action<string> onQueued, Action<string> log, Func<TimeSpan>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _channel = channel is "stable" ? "stable" : "dev"; _known = current.TrimStart('v', 'V'); _ask = ask; _enabled = enabled; _busy = busy; _activity = activity; _report = pendingReport; _delivered = delivered; _onRelease = onRelease; _onQueued = onQueued; _log = log;
        var sw = System.Diagnostics.Stopwatch.StartNew(); _clock = clock ?? (() => sw.Elapsed); _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
    }

    /// The query of one question (also read by the tests): the words and their order are the server's contract.
    public string BuildQuery(bool probe, out IReadOnlyDictionary<string, string> report)
    {
        var p = new List<(string, string)> { ("channel", _channel), ("known", _known) }; bool busy = SafeBool(_busy); _startedAt ??= _clock();
        if (probe) p.Add(("hold", "0")); else if (_clock() - _startedAt < Warmup) p.Add(("hold", WarmupHoldSeconds.ToString())); else if (busy) p.Add(("hold", BusyHoldSeconds.ToString()));   // right after the start the state changes fast: a short hold; a busy program asks short too
        if (busy) p.Add(("busy", "1"));
        if (_ticket > 0) p.Add(("ticket", _ticket.ToString()));   // in the queue by the time of the first request, not at the end at every new question
        WatchActivity? told = null; try { told = _activity(); } catch (Exception) { }
        if (told is not null) { if (told.Act.Length > 0) p.Add(("act", told.Act)); p.Add(("run", told.Connected ? "1" : "0")); if (told.Screen.Length > 0) p.Add(("scr", told.Screen)); }
        IReadOnlyDictionary<string, string> r; try { r = _report(); } catch (Exception) { r = new Dictionary<string, string>(); } report = r;
        foreach (var kv in r) p.Add((kv.Key, kv.Value));
        return WaitUrl + "?" + string.Join("&", p.Select(x => Uri.EscapeDataString(x.Item1) + "=" + Uri.EscapeDataString(x.Item2)));
    }
    static bool SafeBool(Func<bool> f) { try { return f(); } catch (Exception) { return false; } }

    /// Keeps the loop alive (2026-12-01: the stats site never counted the owner's PC for a whole day while the app said nothing; the loop was started as a forgotten task, so a fault or an early end was invisible and final).
    /// Whatever ends `run` (a fault, a quiet return) is written down and the loop starts again after `pause`; only the cancellation ends it.
    public static async Task Supervise(Func<CancellationToken, Task> run, Action<string> log, TimeSpan pause, CancellationToken ct, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        delay ??= (t, c) => Task.Delay(t, c); int restarts = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await run(ct); if (ct.IsCancellationRequested) return; log("update: the watcher of the server ended by itself: it is started again"); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log($"update: the watcher of the server failed ({e.GetType().Name}: {e.Message}): it is started again"); }
            restarts++; try { await delay(pause, ct); } catch (OperationCanceledException) { return; }
            if (restarts > 1000) return;   // a loop that cannot stay up for 1000 tries is not restarted for ever
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        int failures = 0; _log($"update: the watcher of the server started (channel {_channel}, known version {_known}, {(SafeBool(_enabled) ? "on" : "off: needs «Обновлять программу самой» and «делиться присутствием»")})");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!SafeBool(_enabled)) { Reachable = false; _probed = false; await _delay(DisabledRecheck, ct); continue; }
                bool probe = !_probed; var started = _clock(); JsonObject answer; IReadOnlyDictionary<string, string> report;
                try { var url = BuildQuery(probe, out report); answer = await _ask(url, probe ? ProbeTimeout : ReadTimeout, ct); }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _probed = false; Reachable = false; failures++; if (failures == 1 || failures % 10 == 0) _log($"update: the update queue of the server is unavailable ({e.Message}), try {failures}: the program checks by itself");
                    await _delay(FailurePause(failures), ct); continue;
                }
                if (report.Count > 0) { try { _delivered(report); } catch (Exception) { } }
                if (!probe && _clock() - started >= TimeSpan.FromSeconds(5)) _log($"update: the server answered the held question after {(_clock() - started).TotalSeconds:0} s: no news");
                failures = 0; Reachable = true; if (probe) { _probed = true; _log("update: waiting for the server's signal about a new version"); }
                bool allowed = Accept(answer); if (probe || allowed) continue;
                if (_clock() - started < QuickAnswer) await _delay(QuickAnswerPause, ct);   // an honest «no news» comes no sooner than the hold: a quick empty answer is a fault, and without a pause it would flood the server
            }
            catch (OperationCanceledException) { return; }
        }
    }

    /// true: the server allowed the update to a version newer than the known one.
    public bool Accept(JsonObject answer)
    {
        var version = (answer["version"]?.ToString() ?? "").TrimStart('v', 'V');
        if (version.Length == 0 || ReleaseManifest.CompareVersions(version, _known) <= 0) return false;
        if (answer["changed"]?.GetValue<bool>() is true)
        {
            _known = version; _queued = ""; _ticket = 0; _log($"update: the server allowed the update to v{version}"); Notify(_onRelease, version); return true;   // remembered before the call: the permission comes once per version
        }
        if (answer["queued"]?.GetValue<bool>() is true)
        {
            if (_queued != version) _ticket = 0;
            if (_ticket == 0 && int.TryParse(answer["ticket"]?.ToString(), out var t) && t > 0) _ticket = t;
            if (_queued != version) { _queued = version; _log($"update: v{version} is out: waiting in the download queue"); Notify(_onQueued, version); }
            return false;
        }
        var held = answer["held"]?.ToString() ?? "";
        if (held.Length > 0 && _held != held + ":" + version)
        {
            _held = held + ":" + version;
            _log($"update: v{version} is out: " + held switch { "stage" => "the server hands it out in stages, this program's turn has not come", "halted" => "the server stopped handing it out", "busy" => "the program is busy: it updates when free", _ => "the server asks to wait" });
        }
        return false;
    }
    static void Notify(Action<string> cb, string version) { try { cb(version); } catch (Exception) { } }
}
