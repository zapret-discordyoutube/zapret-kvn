using System.Diagnostics;
using Kvn.Domain;
namespace Kvn.Core;

/// Says when the window stops answering and WHAT it was busy with (docs/design/logging-v2.md). A thread that is not the window's posts a tiny callback to the window's queue several times a second; if the
/// callback does not run within the threshold, the window is stalled: while it is, the thread reads what the window thread has open (`Tracing.Doing`) and, once the window answers again, writes ONE line
/// with the time and the longest-open operation. Quiet mode (stable) pings once a second and only reports stalls of 0.7 s and more; detailed mode (Dev) pings four times a second and reports 120 ms and more.
public sealed class UiWatchdog : IDisposable
{
    readonly Func<Action, bool> _enqueue; readonly int _uiThread; readonly Thread _thread; volatile bool _stop;
    int _stalls; double _worstMs, _maxLatencyMs; long _pings; readonly object _gate = new();

    public UiWatchdog(Func<Action, bool> enqueue, int uiManagedThreadId)
    { _enqueue = enqueue; _uiThread = uiManagedThreadId; _thread = new Thread(Run) { IsBackground = true, Name = "ui-watchdog", Priority = ThreadPriority.AboveNormal }; _thread.Start(); }

    /// The numbers since the last call, for the minute summary: pings answered, the slowest answer, stalls and the worst stall.
    public (long Pings, double MaxLatencyMs, int Stalls, double WorstStallMs) Take()
    { lock (_gate) { var r = (_pings, _maxLatencyMs, _stalls, _worstMs); _pings = 0; _maxLatencyMs = 0; _stalls = 0; _worstMs = 0; return r; } }

    void Run()
    {
        using var answered = new ManualResetEventSlim(false);
        while (!_stop)
        {
            bool detailed = Tracing.Detailed; int interval = detailed ? 250 : 1000, threshold = detailed ? 120 : 700;
            answered.Reset(); long sent = Stopwatch.GetTimestamp();
            if (!_enqueue(() => answered.Set())) { Thread.Sleep(1000); continue; }   // the window is closing
            if (answered.Wait(threshold)) { double ms = Stopwatch.GetElapsedTime(sent).TotalMilliseconds; lock (_gate) { _pings++; if (ms > _maxLatencyMs) _maxLatencyMs = ms; } Thread.Sleep(Math.Max(10, interval - (int)ms)); continue; }
            // stalled: watch what the window thread has open until it answers (at most a minute), keeping the longest-open operation seen
            string? path = null; double pathMs = 0;
            while (!_stop && !answered.Wait(50) && Stopwatch.GetElapsedTime(sent).TotalSeconds < 60)
                if (Tracing.Doing(_uiThread) is { } d && d.Ms >= pathMs) { path = d.Path; pathMs = d.Ms; }
            if (_stop) return; double total = Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
            lock (_gate) { _pings++; _stalls++; if (total > _worstMs) _worstMs = total; if (total > _maxLatencyMs) _maxLatencyMs = total; }
            Tracing.Write("WARN", "ui", $"интерфейс не отвечал {total:0} мс; занят: {(path is null ? "чем-то вне отслеживаемых операций (сборка мусора, рисование или чужой код)" : $"{path} ({pathMs:0} мс на этом шаге)")}");
            Thread.Sleep(interval);
        }
    }

    public void Dispose() { _stop = true; }
}
