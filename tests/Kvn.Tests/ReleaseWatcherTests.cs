using System.Text.Json.Nodes;
using Kvn.Services.Updates;
using Xunit;
namespace Kvn.Tests;

/// The new app holds the same long question to the statistics server as the old one (`/api/zapret/kvn/wait`), on channel `dev` or `stable`, so the site counts it. The replies are REAL captures of the production server (2026-12-01), kept as files.
public class ReleaseWatcherTests
{
    static JsonObject Real(string name) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", name)))!;
    static ReleaseWatcher Make(string channel, string known, ReleaseWatcher.Ask ask, Func<WatchActivity?>? act = null, Func<bool>? busy = null, Func<IReadOnlyDictionary<string, string>>? report = null, Action<IReadOnlyDictionary<string, string>>? delivered = null, Func<TimeSpan>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null, List<string>? released = null, Action<string>? log = null)
        => new(channel, known, ask, () => true, busy ?? (() => false), act ?? (() => null), report ?? (() => new Dictionary<string, string>()), delivered ?? (_ => { }), v => released?.Add(v), _ => { }, log ?? (_ => { }), clock, delay);

    [Fact]
    public void The_real_server_replies_for_both_channels_are_no_permission_for_a_dev_build()
    {
        var dev = Make("dev", "0.9.0.33", (_, _, _) => Task.FromResult(Real("wait-reply.dev.json"))); var stable = Make("stable", "0.9.0.33", (_, _, _) => Task.FromResult(Real("wait-reply.stable.json")));
        Assert.False(dev.Accept(Real("wait-reply.dev.json")));      // the dev channel has no release the server knows: an empty version
        Assert.False(stable.Accept(Real("wait-reply.stable.json"))); // the stable line of the old app (0.8.144) is older than 0.9.0.33
        var old = Make("stable", "0.8.100", (_, _, _) => Task.FromResult(Real("wait-reply.stable.json")));
        Assert.False(old.Accept(Real("wait-reply.stable.json")));   // newer, but «changed: false»: the server did not allow it yet
    }

    [Fact]
    public void A_grant_a_queue_place_and_a_hold_are_told_apart_and_a_grant_comes_once_per_version()
    {
        var released = new List<string>(); var w = Make("dev", "0.9.0.33", (_, _, _) => Task.FromResult(new JsonObject()), released: released);
        Assert.False(w.Accept(new JsonObject { ["version"] = "0.9.0.34", ["changed"] = false, ["queued"] = true, ["ticket"] = 12 }));
        Assert.True(w.BuildQuery(false, out _).Contains("ticket=12"));                       // the place in the queue is named in the next question
        Assert.False(w.Accept(new JsonObject { ["version"] = "0.9.0.34", ["held"] = "stage" })); Assert.Empty(released);
        Assert.True(w.Accept(new JsonObject { ["version"] = "0.9.0.34", ["changed"] = true })); Assert.Equal(new[] { "0.9.0.34" }, released);
        Assert.False(w.Accept(new JsonObject { ["version"] = "0.9.0.34", ["changed"] = true })); Assert.Single(released);   // the same version again is not newer than the known one now
        Assert.DoesNotContain("ticket=", w.BuildQuery(false, out _));                         // the ticket is spent with the grant
    }

    [Fact]
    public void The_question_carries_channel_version_hold_busy_activity_and_the_report_once()
    {
        var now = TimeSpan.Zero; var report = new Dictionary<string, string> { ["prev"] = "0.9.0.32", ["took"] = "71", ["via"] = "files", ["dl"] = "8400" };
        var w = Make("dev", "0.9.0.33", (_, _, _) => Task.FromResult(new JsonObject()), () => new WatchActivity("tray", true, "5p"), () => true, () => report, clock: () => now);
        var probe = w.BuildQuery(true, out var r1); Assert.StartsWith(ReleaseWatcher.WaitUrl + "?channel=dev&known=0.9.0.33&hold=0", probe); Assert.Contains("&busy=1", probe); Assert.Contains("&act=tray&run=1&scr=5p", probe); Assert.Contains("&prev=0.9.0.32&took=71&via=files&dl=8400", probe); Assert.Equal(4, r1.Count);
        Assert.Contains("hold=45", w.BuildQuery(false, out _));                             // in the first two minutes the question is held short
        now = TimeSpan.FromMinutes(3); Assert.Contains("hold=15", w.BuildQuery(false, out _));   // later a busy program asks short, too
    }

    /// The three answers the LIVE server gives a dev program (2026-12-01, after it learned the signed pointer of the new app; asked as `known=0.9.0.30` plain, the same with `busy=1`, and `known=0.9.0.40`): a grant, a hold because the program is busy, and «nothing newer».
    [Fact]
    public void The_live_servers_grant_busy_hold_and_nothing_newer_are_read_as_they_should_for_a_dev_program()
    {
        var released = new List<string>(); var w = Make("dev", "0.9.0.30", (_, _, _) => Task.FromResult(new JsonObject()), released: released);
        Assert.False(w.Accept(Real("wait-reply.dev-busy.real.json"))); Assert.Empty(released);                          // busy: the program waits, nothing is installed
        Assert.True(w.Accept(Real("wait-reply.dev-grant.real.json"))); Assert.Equal(new[] { "0.9.0.40" }, released);     // a grant: once
        Assert.False(w.Accept(Real("wait-reply.dev-grant.real.json"))); Assert.Single(released);
        var current = Make("dev", "0.9.0.40", (_, _, _) => Task.FromResult(new JsonObject()), released: released); Assert.False(current.Accept(Real("wait-reply.dev-current.real.json"))); Assert.Single(released);
        Assert.Equal("dev", ((string?)Real("wait-reply.dev-grant.real.json")["channel"]));
    }

    [Fact]
    public void A_loop_that_fails_or_ends_by_itself_is_written_down_and_started_again_until_it_is_cancelled()
    {
        var log = new List<string>(); var delays = new List<TimeSpan>(); int runs = 0; var cts = new CancellationTokenSource();
        ReleaseWatcher.Supervise(ct => { runs++; if (runs == 1) throw new InvalidOperationException("boom"); if (runs == 2) return Task.CompletedTask; cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; },
            log.Add, TimeSpan.FromSeconds(30), cts.Token, (t, _) => { delays.Add(t); return Task.CompletedTask; }).GetAwaiter().GetResult();
        Assert.Equal(3, runs); Assert.Contains(log, l => l.Contains("failed") && l.Contains("InvalidOperationException") && l.Contains("boom")); Assert.Contains(log, l => l.Contains("ended by itself"));
        Assert.Equal(new[] { TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30) }, delays);   // a pause before each start again, none after the end
    }

    [Fact]
    public void The_watcher_says_when_it_starts_and_whether_it_is_on_and_every_tenth_failure_not_only_the_first()
    {
        var log = new List<string>(); int calls = 0; var cts = new CancellationTokenSource();
        var w = Make("dev", "0.9.0.37", (url, _, _) => { calls++; if (calls >= 22) { cts.Cancel(); return Task.FromResult(new JsonObject()); } throw new HttpRequestException("blocked"); }, log: log.Add, delay: (t, ct) => Task.CompletedTask);
        w.RunAsync(cts.Token).GetAwaiter().GetResult();
        Assert.Contains(log, l => l.Contains("started") && l.Contains("channel dev") && l.Contains("0.9.0.37"));
        Assert.Equal(3, log.Count(l => l.Contains("unavailable")));   // the 1st, the 10th and the 20th failure
    }

    [Fact]
    public void The_loop_probes_first_delivers_the_report_once_and_backs_off_after_failures_and_quick_answers()
    {
        var urls = new List<string>(); var delays = new List<TimeSpan>(); var delivered = 0; var report = new Dictionary<string, string> { ["fail"] = "0.9.0.34", ["why"] = "swap" }; int calls = 0;
        var cts = new CancellationTokenSource(); ReleaseWatcher w = null!;
        w = Make("dev", "0.9.0.33", (url, _, _) =>
        {
            urls.Add(url); calls++; if (calls == 1) return Task.FromResult(Real("wait-reply.dev.json"));   // the probe
            if (calls is 2 or 3) throw new HttpRequestException("blocked"); if (calls == 4) return Task.FromResult(Real("wait-reply.dev.json")); cts.Cancel(); return Task.FromResult(new JsonObject());
        }, report: () => report.Count > 0 && delivered == 0 ? report : new Dictionary<string, string>(), delivered: _ => delivered++, delay: (t, ct) => { delays.Add(t); return Task.CompletedTask; });
        w.RunAsync(cts.Token).GetAwaiter().GetResult();
        Assert.Contains("hold=0", urls[0]); Assert.Contains("&fail=0.9.0.34&why=swap", urls[0]); Assert.Equal(1, delivered); Assert.DoesNotContain("fail=", urls[1]);   // delivered once with the answer
        Assert.Equal(new[] { TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), ReleaseWatcher.QuickAnswerPause }, delays.Take(3).ToArray());   // a failure, a second failure, then a quick empty answer is a fault too
        Assert.Equal(TimeSpan.FromSeconds(180), ReleaseWatcher.FailurePause(3)); Assert.Equal(TimeSpan.FromSeconds(180), ReleaseWatcher.FailurePause(5000));   // never overflows
    }

    [Fact]
    public void The_screen_rule_is_the_one_of_the_old_app_and_a_game_is_remembered_for_ten_minutes()
    {
        Assert.False(ScreenState.IsFullscreen(1, 'b'));        // away from the PC: nothing stops an update
        Assert.True(ScreenState.IsFullscreen(3, 'p')); Assert.True(ScreenState.IsFullscreen(4, 's')); Assert.True(ScreenState.IsFullscreen(5, 'b'));   // Direct3D game, presentation, a borderless game that Windows calls a plain window
        Assert.True(ScreenState.IsFullscreen(2, 'f')); Assert.False(ScreenState.IsFullscreen(2, 'p')); Assert.False(ScreenState.IsFullscreen(5, 'p')); Assert.False(ScreenState.IsFullscreen(2, 's'));
        Assert.Equal("5p", ScreenState.Code(5, 'p')); Assert.Equal("", ScreenState.Code(0, 'p'));
        ScreenState.ForgetMemory(); var t0 = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(ScreenState.FullscreenActive(() => (3, 'p'), t0)); Assert.True(ScreenState.FullscreenActive(() => (5, 'p'), t0.AddMinutes(9)));   // minimised the game: still waits
        Assert.False(ScreenState.FullscreenActive(() => (5, 'p'), t0.AddMinutes(11))); Assert.False(ScreenState.FullscreenActive(() => (1, 'p'), t0.AddMinutes(1)));
        ScreenState.ForgetMemory(); var (state, fg) = ScreenState.Read(); Assert.True(state >= 0); Assert.True(fg == '\0' || "fbpso".Contains(fg));   // the real Windows of this machine answers without an exception
    }
}

public class UpdateReportsTests
{
    static string Dir() { var d = Path.Combine(Path.GetTempPath(), "kvn-rep-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }
    static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_update_that_stayed_reports_where_it_came_from_how_long_and_how_much_and_is_delivered_once()
    {
        var d = Dir(); UpdateReports.Begin(d, "0.9.0.34", "0.9.0.33", 8_400_000, T0);
        UpdateReports.OnStart(d, "0.9.0.33", _ => false, T0.AddSeconds(30)); Assert.Empty(UpdateReports.Pending(d));       // staged but not applied yet: nothing to tell, the record waits
        UpdateReports.OnStart(d, "0.9.0.34", _ => false, T0.AddSeconds(71));
        var r = UpdateReports.Pending(d); Assert.Equal(("0.9.0.33", "71", "files", "8203"), (r["prev"], r["took"], r["via"], r["dl"]));
        UpdateReports.Delivered(d); Assert.Empty(UpdateReports.Pending(d)); UpdateReports.OnStart(d, "0.9.0.34", _ => false, T0.AddSeconds(99)); Assert.Empty(UpdateReports.Pending(d));   // the record is spent
    }

    [Fact]
    public void An_update_the_launcher_rolled_back_reports_the_version_and_a_short_code()
    {
        var d = Dir(); UpdateReports.Begin(d, "0.9.0.34", "0.9.0.33", 1000, T0); UpdateReports.OnStart(d, "0.9.0.33", v => v == "0.9.0.34", T0.AddSeconds(90));
        var r = UpdateReports.Pending(d); Assert.Equal(("0.9.0.34", "swap"), (r["fail"], r["why"])); Assert.Matches("^[a-z][a-z0-9]{0,15}$", r["why"]);   // the server accepts only this shape of a code
    }
}
