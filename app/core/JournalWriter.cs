using System.Collections.Concurrent;
using System.Text;
namespace Kvn.Core;

/// The journal on disk (`logs\app.log`, two files of up to 2 MB). Lines wait in a queue; `Flush` starts ONE write of everything queued on a pool thread and returns at once: the window thread must never wait for the disk or for the redaction of the lines
/// (it used to wait up to 3 s, four times a second: freezes of 220-1500 ms in the owner's journals of 2026-11-30 and 12-01). `FlushAndWait` is for the exit only, where the last lines must be on disk before the process ends.
public sealed class JournalWriter(string directory, Func<string, string> redact)
{
    readonly ConcurrentQueue<(DateTime At, LogLine Line)> _queue = new(); readonly object _gate = new();
    public const long MaxBytes = 2 * 1024 * 1024;
    public void Enqueue(DateTime at, LogLine line) => _queue.Enqueue((at, line));
    public bool Pending => !_queue.IsEmpty;
    /// Writes what is queued; the task completes when it is on disk. Never throws.
    public Task Flush() => _queue.IsEmpty ? Task.CompletedTask : Task.Run(WriteAll);
    public void FlushAndWait(TimeSpan limit) { try { Flush().Wait(limit); } catch (AggregateException) { } }

    void WriteAll()
    {
        lock (_gate)
            try
            {
                var text = new StringBuilder();
                while (_queue.TryDequeue(out var item)) text.Append($"{item.At:yyyy-MM-dd HH:mm:ss.fff} {item.Line.Level,-5} {item.Line.Source,-8} {redact(item.Line.Text)}{Environment.NewLine}");
                if (text.Length == 0) return;
                Directory.CreateDirectory(directory); var f = Path.Combine(directory, "app.log");
                if (File.Exists(f) && new FileInfo(f).Length > MaxBytes) File.Move(f, Path.Combine(directory, "app.1.log"), true);
                File.AppendAllText(f, text.ToString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
