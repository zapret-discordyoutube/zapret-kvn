using System.Collections.Concurrent; using Kvn.Services; using Xunit;
namespace Kvn.Tests;

/// Without the guard each of these ends the process of the tests.
public class BackgroundGuardTests
{
    static async void Forgotten() { await Task.Yield(); throw new InvalidOperationException("async void"); }

    [Fact]
    public async Task A_failure_outside_the_window_is_told_and_the_process_goes_on()
    {
        var told = new ConcurrentBag<string>(); BackgroundGuard.Tell(e => { if (e.Message is "thread" or "timer" or "async void" or "pool") told.Add(e.Message); throw new Exception("the listener itself"); });
        try
        {
            var thread = new Thread(() => throw new InvalidOperationException("thread")); thread.Start(); Assert.True(thread.Join(60_000));
            using var timer = new Timer(_ => throw new InvalidOperationException("timer"), null, 1, Timeout.Infinite); ThreadPool.QueueUserWorkItem(_ => throw new InvalidOperationException("pool")); await Task.Run(Forgotten);
            for (var until = DateTime.UtcNow.AddSeconds(60); told.Count < 4 && DateTime.UtcNow < until;) await Task.Delay(20);
            Assert.Equal(new[] { "async void", "pool", "thread", "timer" }, told.Order(StringComparer.Ordinal).ToArray());
        }
        finally { BackgroundGuard.Tell(null); }
    }
}
