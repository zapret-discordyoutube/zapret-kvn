using System.Collections.Concurrent;
using Kvn.Core;
using Kvn.Domain;
using Xunit;
namespace Kvn.Tests;

/// The measuring journal (docs/design/logging-v2.md) on a real thread with a real message queue: nothing is mocked but the window itself, which is a thread that runs what is posted to it, the way the window thread does.
[Collection("Tracing")]
public class TracingTests
{
    sealed class Capture : IDisposable
    {
        public readonly ConcurrentQueue<(string Level, string Area, string Text)> Lines = new(); readonly Action<string, string, string>? _old; readonly bool _oldDetailed;
        public Capture(bool detailed) { _old = Tracing.Sink; _oldDetailed = Tracing.Detailed; Tracing.Detailed = detailed; Tracing.Sink = (l, a, t) => { if (a is "тест" or "ui") Lines.Enqueue((l, a, t)); }; }   // only this test's own areas: a command of another test running in parallel writes to the same static sink too
        public void Dispose() { Tracing.Sink = _old; Tracing.Detailed = _oldDetailed; }
    }

    [Fact]
    public void Quiet_mode_writes_only_a_slow_operation_and_detailed_mode_writes_every_operation_over_its_threshold()
    {
        using (var quiet = new Capture(detailed: false))
        {
            using (Tracing.Begin("тест", "быстро", detailMs: 0, slowMs: 200)) { }
            Assert.Empty(quiet.Lines);   // the stable build writes nothing for an ordinary operation
            using (Tracing.Begin("тест", "медленно", detailMs: 0, slowMs: 30)) Thread.Sleep(60);
            var line = Assert.Single(quiet.Lines); Assert.Equal("WARN", line.Level); Assert.Contains("медленно: медленно", line.Text);
        }
        using var detailed = new Capture(detailed: true);
        using (Tracing.Begin("тест", "быстро", detailMs: 1000, slowMs: 5000)) { }
        Assert.Empty(detailed.Lines);   // under its own threshold even the detailed journal stays silent
        using (Tracing.Begin("тест", "заметно", detailMs: 10, slowMs: 5000)) Thread.Sleep(40);
        var d = Assert.Single(detailed.Lines); Assert.Equal("INFO", d.Level); Assert.Matches(@"заметно — \d+ мс", d.Text);
    }

    [Fact]
    public void Nested_operations_are_visible_from_another_thread_while_they_run_and_gone_afterwards()
    {
        using var cap = new Capture(false); int worker = 0; var inside = new ManualResetEventSlim(); var release = new ManualResetEventSlim();
        var t = new Thread(() => { worker = Environment.CurrentManagedThreadId; using (Tracing.Begin("окно", "внешняя")) using (Tracing.Begin("список", "внутренняя")) { inside.Set(); release.Wait(); } }) { IsBackground = true }; t.Start();
        Assert.True(inside.Wait(5000)); Thread.Sleep(30); var doing = Tracing.Doing(worker);
        Assert.NotNull(doing); Assert.Equal("окно: внешняя > список: внутренняя", doing!.Value.Path); Assert.True(doing.Value.Ms >= 20);
        release.Set(); t.Join(); Assert.Null(Tracing.Doing(worker));
    }

    [Fact]
    public void The_watchdog_names_what_a_frozen_window_thread_was_busy_with_and_stays_silent_for_a_healthy_one()
    {
        using var cap = new Capture(detailed: true); var queue = new BlockingCollection<Action>(); var stop = false; int uiId = 0;
        var ui = new Thread(() => { uiId = Environment.CurrentManagedThreadId; while (!stop) { if (queue.TryTake(out var a, 20)) a(); } }) { IsBackground = true, Name = "fake-window" }; ui.Start();
        while (uiId == 0) Thread.Sleep(5);
        using var dog = new UiWatchdog(a => { if (queue.IsAddingCompleted) return false; queue.Add(a); return true; }, uiId);
        Thread.Sleep(700); Assert.DoesNotContain(cap.Lines, l => l.Area == "ui");   // a window that answers in time is not reported
        queue.Add(() => { using (Tracing.Begin("окно", "тяжёлый обработчик")) { GC.Collect(2, GCCollectionMode.Forced, true); Thread.Sleep(900); } });
        var deadline = DateTime.UtcNow.AddSeconds(8); while (!cap.Lines.Any(l => l.Area == "ui") && DateTime.UtcNow < deadline) Thread.Sleep(50);
        var stall = cap.Lines.First(l => l.Area == "ui"); Assert.Equal("WARN", stall.Level); Assert.Contains("тяжёлый обработчик", stall.Text); Assert.Matches(@"не отвечал [6-9]\d\d|не отвечал 1\d\d\d", stall.Text);
        Assert.Matches(@"за это время: сборок мусора [1-9]\d* \(из них полных [1-9]\d*\), пауза в них \d+ мс; ошибок страниц памяти \d+", stall.Text);   // the line says what the memory manager did during the stall (a real forced collection ran inside it)
        var stats = dog.Take(); Assert.True(stats.Stalls >= 1); Assert.True(stats.WorstStallMs >= 600);
        stop = true; queue.CompleteAdding(); ui.Join(2000);
    }
}
