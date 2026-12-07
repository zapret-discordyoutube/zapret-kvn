using System.Text;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Our own service's list follows the server when the app is opened (s5x6 2026-12-07: during a NaiveProxy outage the service published a one-row list for two hours; the row that stayed
/// kept working, so no failed line ever refetched, and with the 6 h interval people stayed piled on that one server long after the full list was back). Real subscription body, real
/// HTTP server with the service's own headers, the real scheduler.
public class SubscriptionFreshnessTests
{
    static AppPaths TempPaths() { var d = Path.Combine(Path.GetTempPath(), "kvn-fresh-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return new AppPaths(d, Path.Combine(d, "data")); }

    /// The first link of the real body, alone: what the service published during the outage.
    static byte[] OneRow(byte[] body)
    {
        var text = Encoding.UTF8.GetString(body); if (!text.Contains("://")) text = Encoding.UTF8.GetString(Convert.FromBase64String(text.Trim()));
        return Encoding.UTF8.GetBytes(text.Split('\n').First(l => l.Contains("://")).Trim() + "\n");
    }

    static async Task Until(Func<bool> done, string what) { var end = DateTime.UtcNow.AddSeconds(20); while (!done()) { if (DateTime.UtcNow > end) throw new TimeoutException(what); await Task.Delay(50); } }

    [RealDataFact]
    public async Task Opening_the_app_refetches_the_service_list_once_it_is_an_hour_old_and_brings_back_the_full_list()
    {
        var full = RealData.Body("vless"); using var server = new RealBodyServer(OneRow(full));
        var lib = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService());
        var sub = await lib.AddSubscriptionAsync("", server.Url);
        Assert.True(sub.Service); Assert.Equal(6, sub.UpdateHours); Assert.Single(lib.State.Servers);   // the outage list, with the service's 6 h interval

        // a fresh list is not fetched again however often the window opens
        Assert.False(Library.IsDue(sub, DateTime.UtcNow)); Assert.False(Library.IsDueOnOpen(sub, DateTime.UtcNow));
        // an hour later the 6 h interval still holds, but opening the app asks the server
        var later = DateTime.UtcNow.AddMinutes(61);
        Assert.False(Library.IsDue(sub, later)); Assert.True(Library.IsDueOnOpen(sub, later));
        // only our own service: another provider's list keeps its own interval
        sub.Service = false; Assert.False(Library.IsDueOnOpen(sub, later)); sub.Service = true;
        // a failed fetch's pause holds here too
        sub.BackoffUntil = later.AddMinutes(5); Assert.False(Library.IsDueOnOpen(sub, later)); sub.BackoffUntil = null;

        // the real scheduler: the window opens an hour after the outage list was taken, the server has the full list again
        server.Body = full; sub.LastSuccessAt = DateTime.UtcNow.AddMinutes(-61); int hits = server.Hits;
        var old = SubscriptionScheduler.OpenDelay; SubscriptionScheduler.OpenDelay = TimeSpan.Zero;
        using var sched = new SubscriptionScheduler(lib, () => 0, () => new SubscriptionSchedule(CheckOnStartup: false, CheckIntervalMinutes: 1440));
        try
        {
            var finished = 0; sched.Finished += (_, _, _) => Interlocked.Increment(ref finished);
            sched.CheckOnOpen(); await Task.Delay(300); Assert.Equal(hits, server.Hits);   // before Start (a picture-taking or test run) nothing is fetched
            sched.Start(); sched.CheckOnOpen(); sched.CheckOnOpen();   // two opens at once (window shown and a connection made) fetch once
            await Until(() => finished >= 1, "no refresh after the window opened"); await Task.Delay(500);
            Assert.Equal(hits + 1, server.Hits); Assert.Equal(RealData.LoadGolden().Count(g => g.source == "vless"), lib.State.Servers.Count);
            // just refetched: the next open asks nothing
            sched.CheckOnOpen(); await Task.Delay(500); Assert.Equal(hits + 1, server.Hits);
        }
        finally { SubscriptionScheduler.OpenDelay = old; }
    }
}
