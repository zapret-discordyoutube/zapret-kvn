using System.Diagnostics;
using Kvn.Domain;
namespace Kvn.Core;

/// Says when the window stops answering and WHAT it was busy with (docs/design/logging-v2.md). A thread that is not the window's posts a tiny callback to the window's queue several times a second; if the
/// callback does not run within the threshold, the window is stalled: while it is, the thread reads what the window thread has open (`Tracing.Doing`) and, once the window answers again, writes ONE line
/// with the time and the longest-open operation. Quiet mode (stable) pings twice a second and reports stalls of 0.25 s and more (was 1 s / 0.7 s until 2026-12-03); detailed mode (Dev) pings four times a second and reports 120 ms and more.
public sealed class UiWatchdog : IDisposable
{
    readonly Func<Action, bool> _enqueue; readonly int _uiThread; readonly Thread _thread; volatile bool _stop; readonly uint _nativeUiThread;
    int _stalls; double _worstMs, _maxLatencyMs; long _pings; readonly object _gate = new();

    /// `nativeUiThread` (GetCurrentThreadId of the window thread) turns on the module samples of a stall (`ThreadSampler`); 0 leaves them out.
    public UiWatchdog(Func<Action, bool> enqueue, int uiManagedThreadId, uint nativeUiThread = 0)
    { _enqueue = enqueue; _uiThread = uiManagedThreadId; _nativeUiThread = nativeUiThread; _thread = new Thread(Run) { IsBackground = true, Name = "ui-watchdog", Priority = ThreadPriority.AboveNormal }; _thread.Start(); }

    /// The numbers since the last call, for the minute summary: pings answered, the slowest answer, stalls and the worst stall.
    public (long Pings, double MaxLatencyMs, int Stalls, double WorstStallMs) Take()
    { lock (_gate) { var r = (_pings, _maxLatencyMs, _stalls, _worstMs); _pings = 0; _maxLatencyMs = 0; _stalls = 0; _worstMs = 0; return r; } }

    void Run()
    {
        using var answered = new ManualResetEventSlim(false); var baseline = Snapshot();
        ThreadSampler? sampler = null; try { if (_nativeUiThread != 0) sampler = new ThreadSampler(_nativeUiThread); } catch (Exception) { sampler = null; }
        while (!_stop)
        {
            bool detailed = Tracing.Detailed; int interval = detailed ? 250 : 500, threshold = detailed ? 120 : 250;   // quiet mode reported only 0.7 s and more: the owner's «slight freeze» (2026-12-03) never reached the journal
            WorkerPool.Ask(); answered.Reset(); long sent = Stopwatch.GetTimestamp();
            if (!_enqueue(() => answered.Set())) { Thread.Sleep(1000); continue; }   // the window is closing
            double enqueueMs = Stopwatch.GetElapsedTime(sent).TotalMilliseconds; long waitFrom = Stopwatch.GetTimestamp(); int waitMs = Math.Max(0, threshold - (int)enqueueMs);   // a post that itself blocked past the threshold is a stall too
            if (answered.Wait(waitMs)) { baseline = Snapshot(); double ms = Stopwatch.GetElapsedTime(sent).TotalMilliseconds; lock (_gate) { _pings++; if (ms > _maxLatencyMs) _maxLatencyMs = ms; } Thread.Sleep(Math.Max(10, interval - (int)ms)); continue; }
            // stalled: watch what the window thread has open until it answers (at most a minute), keeping the longest-open operation seen
            // how late this watchdog itself was: a 3.7 s stall with ONE sample (owner 2026-12-07 23:03) means the 50 ms sampling loop did not run either, so either posting the check
            // blocked (enqueueMs) or the whole process stood still (the wait overshot its threshold); both are said in the line instead of guessed
            double lateMs = Math.Max(0, Stopwatch.GetElapsedTime(waitFrom).TotalMilliseconds - waitMs);
            string? path = null; double pathMs = 0; sampler?.Begin();
            // the first look comes at once, before any wait: a stall that ends within the first 50 ms still says where it was (0.9.28 sampled only after a wait, so the owner's 182 ms start stall had no place)
            do
            {
                if (Tracing.Doing(_uiThread) is { } d && d.Ms >= pathMs) { path = d.Path; pathMs = d.Ms; }
                try { sampler?.Sample(); } catch (Exception) { }   // where the thread is, by module: says what «outside tracked operations» was (owner 2026-12-06)
            }
            while (!_stop && !answered.Wait(50) && Stopwatch.GetElapsedTime(sent).TotalSeconds < 60);
            if (_stop) return; double total = Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
            lock (_gate) { _pings++; _stalls++; if (total > _worstMs) _worstMs = total; if (total > _maxLatencyMs) _maxLatencyMs = total; }
            Tracing.Write("WARN", "ui", $"интерфейс не отвечал {total:0} мс; занят: {(path is null ? "чем-то вне отслеживаемых операций (сборка мусора, рисование или чужой код)" : $"{path} ({pathMs:0} мс на этом шаге)")}; {Evidence(baseline)}{Late(enqueueMs, lateMs)}{(sampler?.Summary() is { } where ? "; " + where : "")}");
            baseline = Snapshot(); Thread.Sleep(interval);
        }
    }

    /// Said only when it matters (100 ms and more): posting the check to the window thread blocked, or the watchdog thread itself woke late (then the whole process, not only the window, stood still).
    public static string Late(double enqueueMs, double lateMs) =>
        (enqueueMs >= 100 ? $"; постановка проверки в окно заняла {enqueueMs:0} мс" : "") + (lateMs >= 100 ? $"; наблюдатель сам проснулся позже на {lateMs:0} мс (стоял весь процесс)" : "");

    /// What the runtime and the memory manager did DURING the stall, so that «outside tracked operations» can be told apart: a collection that paused the program (time in the garbage collector), pages the system had taken away and gave back (page faults: the working set of an idle window is trimmed),
    /// or neither (then the window thread was busy with its own drawing or foreign code). Owner's PC 2026-11-30: a blocking collection of 0.4-1.1 s every few minutes while the program sat idle.
    /// Counted from the last ping the window DID answer, so a collection that came and went between two pings is still seen (it can have ended before the stall was noticed); the span includes at most one ping interval of quiet time.
    readonly record struct Memory(TimeSpan GcPause, int Gen0, int Gen2, long Faults);
    static Memory Snapshot() => new(GC.GetTotalPauseDuration(), GC.CollectionCount(0), GC.CollectionCount(2), PageFaults());
    static string Evidence(Memory since)
    {
        var now = Snapshot(); var pause = (now.GcPause - since.GcPause).TotalMilliseconds;
        return $"за это время: сборок мусора {now.Gen0 - since.Gen0} (из них полных {now.Gen2 - since.Gen2}), пауза в них {pause:0} мс; ошибок страниц памяти {now.Faults - since.Faults}";
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct ProcessMemoryCounters { public uint Cb, PageFaultCount; public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [System.Runtime.InteropServices.DllImport("psapi.dll")] static extern bool GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCounters counters, uint size);
    public static long PageFaults() { try { var c = new ProcessMemoryCounters { Cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<ProcessMemoryCounters>() }; return GetProcessMemoryInfo(GetCurrentProcess(), out c, c.Cb) ? c.PageFaultCount : 0; } catch (Exception) { return 0; } }

    public void Dispose() { _stop = true; }
}
