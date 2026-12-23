namespace Kvn.Core;

/// The background threads of the program. Windows gives a program as many as the PC has processors at once and adds more slowly, about one or two a second. A start holds many of them waiting (the output pipes of each core and of each
/// helper program, PowerShell and netsh for the firewall, the router's reply), and then everything else stands in the queue: the connection check, the journal, the answers of the network.
public static class WorkerPool
{
    /// Threads given without delay; an idle one ends by itself, so this costs nothing in quiet time.
    public const int AtOnce = 48;
    public static void Widen() { ThreadPool.GetMinThreads(out int workers, out int ports); ThreadPool.SetMinThreads(Math.Max(workers, AtOnce), Math.Max(ports, AtOnce)); }

    /// How long a piece of background work may wait for a thread before the journal says so.
    public const int LateMs = 500;
    static int _asking;
    /// Called by the window's watchdog a few times a second from its own thread: one empty piece of work goes to the queue and tells how long it waited. A connect of 27 s (owner's PC, 2026-12-23) had two pauses of 9.4 s with nothing in the journal about them.
    public static void Ask(Action<double, int, long>? late = null)
    {
        if (Interlocked.Exchange(ref _asking, 1) == 1) return; long sent = System.Diagnostics.Stopwatch.GetTimestamp();
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(sent).TotalMilliseconds; Volatile.Write(ref _asking, 0); if (ms < LateMs) return;
            int threads = ThreadPool.ThreadCount; long queued = ThreadPool.PendingWorkItemCount;
            if (late is not null) late(ms, threads, queued); else Kvn.Domain.Tracing.Write("WARN", "perf", $"фоновая работа ждала свободного потока {ms:0} мс (потоков {threads}, в очереди {queued})");
        }, null);
    }
}
