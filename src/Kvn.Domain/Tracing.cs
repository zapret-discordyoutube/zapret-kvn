using System.Collections.Concurrent;
using System.Diagnostics;
namespace Kvn.Domain;

/// The measuring side of the journal (docs/design/logging-v2.md): named, timed operations, so that a slow or frozen app says WHAT was slow and WHERE, not only that it was.
/// Two modes, decided by the channel the build belongs to (Dev: detailed; stable: quiet) and by the «Подробный журнал» setting:
///  - quiet: nothing is written for a normal operation; an operation that took `slowMs` or more is one WARN line, and the minute summary is still written;
///  - detailed: every operation of `detailMs` or more is one line with its time, and the stages of a connection, the navigation and the queue of the window are timed.
/// A span costs a stopwatch read and two writes of a per-thread cell (no allocation, no lock, no log call unless the operation was slow); the sink is only called for a line that is written.
public static class Tracing
{
    /// Detailed journal on (Dev builds by default). Read on every span end, so changing it takes effect at once.
    public static volatile bool Detailed;
    /// Where the lines go: (level, area, text). Set once by the app; called from any thread, so it must be thread-safe and quick (a queue).
    public static Action<string, string, string>? Sink;

    public const int DefaultDetailMs = 20, DefaultSlowMs = 250;

    /// The start timeline: how long after the PROCESS started each phase of the start was reached. Written in the detailed journal; the last mark (`Ready`) is one line in either mode, so the start time of every build is in the journal.
    static readonly DateTime ProcessStart = SafeStart();
    static DateTime SafeStart() { try { using var p = Process.GetCurrentProcess(); return p.StartTime; } catch (Exception) { return DateTime.Now; } }
    public static double SinceStartMs => (DateTime.Now - ProcessStart).TotalMilliseconds;
    public static void Mark(string phase) => Detail("запуск", () => $"{phase} — через {SinceStartMs:0} мс после старта процесса");
    public static void Ready(string phase) => Write("INFO", "запуск", $"{phase} — через {SinceStartMs:0} мс после старта процесса");

    public static void Write(string level, string area, string text) => Sink?.Invoke(level, area, text);
    /// A line only for the detailed journal; the text is built only then.
    public static void Detail(string area, Func<string> text) { if (Detailed) Sink?.Invoke("INFO", area, text()); }

    /// `using var _ = Tracing.Begin("servers", "перерисовка списка");` — the time is written when the block ends (see the class comment for when).
    public static Span Begin(string area, string name, int detailMs = DefaultDetailMs, int slowMs = DefaultSlowMs) => new(area, name, detailMs, slowMs, tracked: true);
    /// The same for a block with an `await` in it: only the time is measured. A thread-bound «what is this thread doing» cannot follow a block that continues on another thread.
    public static Span Timed(string area, string name, int detailMs = DefaultDetailMs, int slowMs = DefaultSlowMs) => new(area, name, detailMs, slowMs, tracked: false);

    // ---- who is busy right now: one cell per thread that has ever opened a span; a watchdog on another thread reads it ----
    public sealed class Cell { public long SinceTicks; public volatile string? Path; }
    static readonly ConcurrentDictionary<int, Cell> Cells = new();
    [ThreadStatic] static Cell? _mine;
    static Cell My() => _mine ??= Cells.GetOrAdd(Environment.CurrentManagedThreadId, _ => new Cell());
    /// What the thread (by managed id) is doing: the open operations from the outermost to the innermost ("area: name > area: name") and for how long the innermost has been open; null when none.
    public static (string Path, double Ms)? Doing(int managedThreadId)
    {
        if (!Cells.TryGetValue(managedThreadId, out var c) || c.Path is not { Length: > 0 } p) return null;
        return (p, Stopwatch.GetElapsedTime(Interlocked.Read(ref c.SinceTicks)).TotalMilliseconds);
    }

    public readonly struct Span : IDisposable
    {
        readonly string _area, _name; readonly long _start; readonly int _detailMs, _slowMs; readonly Cell? _cell; readonly string? _prevPath; readonly long _prevSince;
        internal Span(string area, string name, int detailMs, int slowMs, bool tracked)
        {
            _area = area; _name = name; _detailMs = detailMs; _slowMs = slowMs; _start = Stopwatch.GetTimestamp();
            if (!tracked) { _cell = null; _prevPath = null; _prevSince = 0; return; }
            _cell = My(); _prevPath = _cell.Path; _prevSince = Interlocked.Read(ref _cell.SinceTicks);
            _cell.Path = _prevPath is null ? area + ": " + name : _prevPath + " > " + area + ": " + name; Interlocked.Exchange(ref _cell.SinceTicks, _start);
        }
        public void Dispose()
        {
            if (_name is null) return; double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
            if (_cell is not null) { _cell.Path = _prevPath; Interlocked.Exchange(ref _cell.SinceTicks, _prevSince); }
            if (ms >= _slowMs) Write("WARN", _area, $"медленно: {_name} — {ms:0} мс");
            else if (Detailed && ms >= _detailMs) Write("INFO", _area, $"{_name} — {ms:0} мс");
        }
    }
}
