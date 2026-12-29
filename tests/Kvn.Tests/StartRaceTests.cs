using Kvn.Services; using Xunit;
namespace Kvn.Tests;

/// The six cases of the Android StartRaceTest. The waits are guards against a hang; what is checked is the order of events, not the clock.
public class StartRaceTests
{
    static readonly TimeSpan Head = TimeSpan.FromMilliseconds(30);
    static Task Forever(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);
    static Func<CancellationToken, Task<string?>> Spare(string? line) => _ => Task.FromResult(line);

    [Fact]
    public async Task A_line_that_connects_in_its_head_start_is_not_raced()
    {
        bool asked = false; var end = await StartRace.RunAsync<string>(TimeSpan.FromSeconds(60), _ => Task.CompletedTask, () => false, _ => { asked = true; return Task.FromResult<string?>("b"); });
        Assert.Null(end.By); Assert.False(asked);
    }

    [Fact]
    public async Task A_silent_line_is_left_only_for_a_line_that_answered()
    {
        bool stopped = false; var end = await StartRace.RunAsync(Head, async ct => { try { await Forever(ct); } catch (OperationCanceledException) { stopped = true; throw; } }, () => false, Spare("b"));
        Assert.Equal("b", end.By); Assert.True(stopped);
    }

    [Theory]
    [InlineData(null, false)]    // nobody answers: the line keeps its time
    [InlineData("b", true)]      // a slow line whose server has taken a stream is not left
    public async Task The_line_keeps_its_time(string? spare, bool accepted)
    {
        var late = new TaskCompletionSource(); var asked = new TaskCompletionSource(); CancellationToken given = default;
        var race = StartRace.RunAsync(Head, ct => { given = ct; return late.Task; }, () => accepted, _ => { asked.TrySetResult(); return Task.FromResult(spare); });
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(60)); Assert.False(given.IsCancellationRequested); late.SetResult(); Assert.Null((await race.WaitAsync(TimeSpan.FromSeconds(60))).By);
    }

    [Fact]
    public async Task Its_own_failure_is_told_as_it_is_and_a_check_that_cannot_run_proves_nothing()
    {
        var fails = new TaskCompletionSource(); var asked = new TaskCompletionSource();
        var race = StartRace.RunAsync<string>(Head, _ => fails.Task, () => false, _ => { asked.TrySetResult(); throw new InvalidOperationException("no helper"); });
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(60)); fails.SetException(new IOException("refused"));
        Assert.Equal("refused", (await Assert.ThrowsAsync<IOException>(() => race.WaitAsync(TimeSpan.FromSeconds(60)))).Message);
    }

    [Fact]
    public async Task A_person_who_stops_the_start_ends_both()
    {
        using var stop = new CancellationTokenSource(); bool spareEnded = false; var asked = new TaskCompletionSource();
        var race = StartRace.RunAsync<string>(Head, Forever, () => false, async ct => { asked.TrySetResult(); try { await Forever(ct); } finally { spareEnded = true; } return "b"; }, stop.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(60)); stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => race.WaitAsync(TimeSpan.FromSeconds(60))); Assert.True(spareEnded);
    }
}
