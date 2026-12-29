using System.Diagnostics;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The start check with the times of the owner's journal of 2026-12-23 00:17 (Windows 1.0.6, NaiveProxy, connected after 27.4 s): www.google.com took the stream in 2.3 s and stayed silent for 8 s more,
/// connectivitycheck.gstatic.com answered in 1.04 s. Everything runs four times faster than it did there, and the limits tell «did not wait for the silent site» from «waited», not how fast the PC is (the gate of 1.0.7 ran the tests on a loaded one).
[Collection("Timed")]
public class StartProbesTests
{
    static readonly (string, string)[] Sites = { ("www.google.com", "/generate_204"), ("connectivitycheck.gstatic.com", "/generate_204"), ("cp.cloudflare.com", "/generate_204") };
    static TimeSpan Ms(double journal) => TimeSpan.FromMilliseconds(journal / 4);
    static Task<StartProbes.Outcome> Run(Func<string, CancellationToken, Task<Socks5Probe.Staged>> line, double wait, List<string>? log = null, Func<TimeSpan, long, TimeSpan>? accepted = null, TimeSpan? family = null, Task? exited = null, CancellationToken ct = default) =>
        StartProbes.RunAsync(Sites, (h, _, stop) => line(h, stop), Ms(wait), exited ?? new TaskCompletionSource().Task, accepted, family, log is null ? null : log.Add, Ms(1500), Ms(1000), ct);

    static async Task<Socks5Probe.Staged> OwnersLine(string host, CancellationToken stop)
    {
        if (host == "www.google.com") { await Task.Delay(Ms(10318), stop); return new("no answer in 10 s", true, 2300); }
        await Task.Delay(Ms(1042), stop); return new(null, true, 900);
    }

    [Fact]
    public async Task A_silent_first_site_no_longer_holds_a_line_that_answers()
    {
        // The silent site says nothing until it is stopped, so an answer at all proves that nobody waited for it (one after another there would be none). No clock: a loaded PC took 2.83 s where 2.5 were allowed (gate of 1.0.11).
        bool silentStopped = false; var end = await Run(async (host, stop) =>
        {
            if (host != "www.google.com") return await OwnersLine(host, stop);
            try { await Task.Delay(Timeout.Infinite, stop); } catch (OperationCanceledException) { silentStopped = true; throw; } return default!;
        }, 100000);
        // which of the later sites answers first is the mood of a loaded PC (the third one won in the gate of 1.0.22); that it is not the silent one is the point
        Assert.Equal(StartProbes.End.Answered, end.End); Assert.NotEqual("www.google.com", end.Host); Assert.True(end.Number >= 2); Assert.True(silentStopped, "the silent request was left running");
    }

    [Fact]
    public async Task A_line_that_answers_at_once_is_asked_once()
    {
        // no timer in the answer: on the loaded build host a delay of 300 scaled ms outlived the pause before the second request (gate of 1.0.32, 2026-12-28)
        int asked = 0; var end = await Run(async (_, _) => { asked++; await Task.Yield(); return new(null, true, 100); }, 25000);
        Assert.Equal((StartProbes.End.Answered, 1), (end.End, asked));
    }

    [Fact]
    public async Task A_dead_line_ends_after_its_wait_and_every_silent_request_is_in_the_journal()
    {
        var log = new List<string>(); int now = 0, most = 0;
        var end = await Run(async (_, stop) => { most = Math.Max(most, Interlocked.Increment(ref now)); await Task.Delay(Ms(4000), stop); Interlocked.Decrement(ref now); return new("no answer in 4 s", false, -1); }, 5000, log);
        Assert.Equal(StartProbes.End.Silent, end.End); Assert.Equal(3, end.Errors.Count); Assert.InRange(end.Ms, 1200, 6000); Assert.InRange(most, 2, 3); Assert.True(log.Count >= 3); Assert.Contains("www.google.com", log[0]);
    }

    [Fact]
    public async Task A_server_that_took_a_stream_gets_the_longer_wait_and_one_silent_over_IPv6_is_left_for_IPv4()
    {
        // The first request ends at 4 s accepted but unanswered with a wait of 5 s: the wait grows and a later request answers (without it the end would be Silent after the first four).
        int n = 0; var slow = await Run(async (_, stop) => { int k = Interlocked.Increment(ref n); await Task.Delay(Ms(4000), stop); return k < 5 ? new("no answer in 4 s", true, 900) : new(null, true, 900); }, 5000, accepted: (_, _) => Ms(250000));   // far more than it needs: the gate of 1.0.13 ran on a loaded PC, where the fifth request had not begun after 6 s
        Assert.Equal(StartProbes.End.Answered, slow.End);
        var silent = await Run(async (_, stop) => { await Task.Delay(Ms(4000), stop); return new("no answer in 4 s", false, -1); }, 25000, family: Ms(5000));
        Assert.Equal(StartProbes.End.OtherFamily, silent.End);
    }

    [Fact]
    public async Task A_core_that_dies_and_a_pressed_stop_end_the_wait_at_once()
    {
        var gone = await Run(async (_, stop) => { await Task.Delay(Timeout.Infinite, stop); return new("x", false, -1); }, 100000, exited: Task.Delay(Ms(500))); Assert.Equal(StartProbes.End.CoreExited, gone.End);   // the request itself never ends: only the end of the core can
        using var stop = new CancellationTokenSource(Ms(500)); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(async (_, s) => { await Task.Delay(Ms(40000), s); return new("x", false, -1); }, 250000, ct: stop.Token));
    }
}
