using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

public class WorkerPoolTests
{
    /// Forty waiting pieces of work (more than a start of the program holds) no longer make the next one wait.
    [Fact]
    public async Task Work_that_waits_does_not_hold_the_rest_of_the_program()
    {
        WorkerPool.Widen(); ThreadPool.GetMinThreads(out int workers, out _); Assert.True(workers >= WorkerPool.AtOnce);
        using var release = new ManualResetEventSlim(false); var held = Enumerable.Range(0, 40).Select(_ => Task.Run(() => release.Wait(10000))).ToArray();
        try { var clock = System.Diagnostics.Stopwatch.StartNew(); await Task.Run(() => { }); Assert.InRange(clock.ElapsedMilliseconds, 0, 1500); }
        finally { release.Set(); await Task.WhenAll(held); }
    }
}
