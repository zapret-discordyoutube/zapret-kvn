using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Fast failover rules (owner 2026-11-29, a port of the Python 0.8.143/0.8.144). Names are the real ones: rows of the naive entries from the owner's journal and screenshots, the real subscription nodes of the test person.
public class LineFailoverTests
{
    const string Zone = "lines.example";   // the zone of the rows in the owner's journal

    [Theory]
    [InlineData("n228.bebebebe." + Zone, "bebebebe")]
    [InlineData("f301.bebebebe." + Zone, "bebebebe")]
    [InlineData("x964.rufristal." + Zone, "rufristal")]
    [InlineData("t.hiprig." + Zone, "hiprig")]
    [InlineData("hipolyak." + Zone, "lines")]   // three labels: the second one, as in the Python rule
    [InlineData("192.0.2.175", "192.0.2.175")]                                     // an address is its own entry
    [InlineData("[2a04:bac0:2000:2f8::1]", "[2a04:bac0:2000:2f8::1]")]
    [InlineData("HOST.Example.", "host.example")]                                        // case and the trailing dot do not matter
    public void The_entry_of_a_line_is_its_second_label_and_an_address_is_its_own(string host, string expected) => Assert.Equal(expected, LineFailover.EntryKey(host));

    [Fact]
    public void A_failed_line_is_out_for_one_then_five_then_ten_minutes_and_never_forever()
    {
        var book = new LineBook(); var t0 = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(book.InBackoff("a", t0));
        Assert.Equal(TimeSpan.FromMinutes(1), book.NoteFailure("a", t0)); Assert.True(book.InBackoff("a", t0.AddSeconds(59))); Assert.False(book.InBackoff("a", t0.AddSeconds(61)));
        Assert.Equal(TimeSpan.FromMinutes(5), book.NoteFailure("a", t0.AddMinutes(2))); Assert.True(book.InBackoff("a", t0.AddMinutes(6))); Assert.False(book.InBackoff("a", t0.AddMinutes(7.1)));
        Assert.Equal(TimeSpan.FromMinutes(10), book.NoteFailure("a", t0.AddMinutes(8))); Assert.Equal(TimeSpan.FromMinutes(10), book.NoteFailure("a", t0.AddMinutes(30)));   // the fourth and later: still ten, never a ban
        Assert.False(book.InBackoff("b", t0.AddMinutes(8)));   // another line is untouched
    }

    static async Task<List<StoredServer>> RealServersAsync()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-lf-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var lib = new Library(new StateStore(Path.Combine(d, "state.dat")), new SubscriptionService());
        foreach (var source in new[] { "vless", "hysteria2" }) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        return lib.State.Servers.ToList();
    }

    [RealDataFact]
    public async Task The_replacement_skips_lines_in_back_off_and_prefers_another_entry_over_the_next_in_the_list()
    {
        var all = await RealServersAsync(); var book = new LineBook(); var now = DateTime.UtcNow; ServerHealth? Nothing(string _) => null;
        // without a book the old rule stays: the next in the list
        Assert.Equal(all[1].Id, ConnectionSupervisor.PickNext(all, all[0].Id, Nothing)!.Id);
        // a line in back-off is never offered; the others are offered in list order
        book.NoteFailure(all[1].Id, now); Assert.NotEqual(all[1].Id, ConnectionSupervisor.PickNext(all, all[0].Id, Nothing, book, now)!.Id);
        // the real nodes include lines of one entry (the same IP): after one of them fails, the replacement is NOT its sibling while another entry is available
        var byEntry = all.GroupBy(s => LineFailover.EntryKey(s.Server)).FirstOrDefault(g => g.Count() >= 2); Assert.NotNull(byEntry);
        var current = byEntry!.First(); var sibling = byEntry.Skip(1).First(); var rotated = all.Skip(all.IndexOf(current) + 1).Concat(all.Take(all.IndexOf(current))).ToList();
        var fresh = new LineBook(); var pick = ConnectionSupervisor.PickNext(all, current.Id, Nothing, fresh, now)!;
        Assert.NotEqual(LineFailover.EntryKey(current.Server), LineFailover.EntryKey(pick.Server));
        // the same entry only when nothing else is left
        foreach (var s in all.Where(s => s.Id != current.Id && LineFailover.EntryKey(s.Server) != LineFailover.EntryKey(current.Server))) fresh.NoteFailure(s.Id, now);
        Assert.Equal(LineFailover.EntryKey(current.Server), LineFailover.EntryKey(ConnectionSupervisor.PickNext(all, current.Id, Nothing, fresh, now)!.Server));
        // and with every other line out, nothing
        foreach (var s in all.Where(s => s.Id != current.Id)) fresh.NoteFailure(s.Id, now); Assert.Null(ConnectionSupervisor.PickNext(all, current.Id, Nothing, fresh, now));
        // measured health still decides first: an alive, fast line of another entry beats the list order
        var fast = all.First(s => LineFailover.EntryKey(s.Server) != LineFailover.EntryKey(current.Server) && s.Id != all[0].Id); var healthBook = new LineBook();
        Assert.Equal(fast.Id, ConnectionSupervisor.PickNext(all, current.Id, id => id == fast.Id ? new(40, true, 90) : null, healthBook, now)!.Id);
    }

    [RealDataFact]
    public async Task A_spare_line_is_asked_beside_the_start_only_while_there_is_one()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-lf2-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var lib = new Library(new StateStore(Path.Combine(d, "state.dat")), new SubscriptionService());
        foreach (var source in new[] { "vless", "hysteria2" }) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        var paths = new AppPaths(d, Path.Combine(d, "data")); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var settings = new SupervisorSettings();
        using var sup = new ConnectionSupervisor(svc, lib, () => settings) { NetworkPoll = TimeSpan.FromMinutes(5) }; var first = lib.State.Servers.First(s => s.Scheme.StartsWith("hy")); var vless = lib.State.Servers.First(s => s.Scheme == "vless");
        Assert.Null(sup.HeadStart(first)); sup.ReturnProbe = (_, _) => Task.FromResult((true, ""));                                    // nobody can ask a spare line: the full wait
        Assert.Equal(LineFailover.StartReady, sup.HeadStart(first)); Assert.Null(sup.HeadStart(vless));                                // the start of a VLESS line does not touch the server
        foreach (var other in lib.State.Servers.Where(s => s.Id != first.Id)) sup.Book.NoteFailure(other.Id, DateTime.UtcNow);
        Assert.Null(sup.HeadStart(first));                                                                                             // every other line is in back-off: the full wait, nothing to go on with
        settings = new SupervisorSettings(AutoSwitch: false); Assert.Null(sup.HeadStart(first));                                    // automatic switching off: the full wait
        Assert.True(LineFailover.StartReady < Kvn.Cores.ConnectionSession.DefaultNaiveReadyWait); Assert.True(LineFailover.StartReadyAmnezia < Kvn.Cores.ConnectionSession.DefaultAmneziaHandshakeWait); Assert.True(LineFailover.StartReadyAmnezia > LineFailover.StartReady);
    }
}

public class SwitchToastTests
{
    [Theory]
    [InlineData("линия молчит: нет ответа через туннель", "Hipofinki · Rufristal", "Линия не ответила за 5 с. Подключаюсь к «Hipofinki · Rufristal»")]
    [InlineData("сервер не поднимается", "Tinaveve · Timentry", "Сервер не ответил. Подключаюсь к «Tinaveve · Timentry»")]
    [InlineData("сервер теряет новые соединения", "Hipofinki · Rufristal", "Сервер теряет новые соединения. Перехожу на «Hipofinki · Rufristal»")]
    [InlineData("умная проверка скорости", "Hipolyak · VLESS WS · TLS · V22", "Переключено на «Hipolyak · VLESS WS · TLS · V22»")]
    [InlineData("ваш сервер снова отвечает", "Bebebebe · NaiveProxy", "Ваш сервер «Bebebebe · NaiveProxy» снова отвечает: возвращаюсь на него")]
    public void The_person_is_told_why_the_app_left_a_line_with_the_real_names_of_the_rows(string why, string name, string expected) => Assert.Equal(expected, Kvn.Core.MainVM.SwitchToastText(why, name));
}

/// The way back to the person's own server (owner 2026-12-11). The timeline is the real one of vpnbot's report: the NaiveProxy entries failed at 01:10 UTC on 2026-12-08 and answered again at 03:46;
/// 6 of 15 reporting installs were still on the VLESS/Hysteria2 replacement afterwards. Ids are the rows of that night (a naive line of the Bebebebe entry, the VLESS line the app moved to).
public class FailbackPlanTests
{
    const string Pick = "n228.bebebebe.lines.example", Away = "v22.hipolyak.lines.example", Other = "x964.rufristal.lines.example";
    static readonly DateTime Down = new(2026, 12, 8, 1, 10, 0, DateTimeKind.Utc), Back = new(2026, 12, 8, 3, 46, 0, DateTimeKind.Utc);
    sealed class FixedRandom(double value) : Random { public override double NextDouble() => value; }
    static FailbackPlan Plan(double rng = 0.5) { var p = new FailbackPlan(new FixedRandom(rng)); p.PersonConnected(Pick); return p; }

    [Fact]
    public void After_the_real_outage_the_app_is_back_on_the_pick_two_minutes_after_it_answers_having_knocked_only_eight_times()
    {
        var plan = Plan(); Assert.True(plan.LeftFailed(Pick, Away, Down)); Assert.True(plan.Pending); Assert.Equal(Away, plan.AwayOn);
        var checks = new List<DateTime>(); var t = Down; DateTime? returnedAt = null;
        while (t < Down.AddHours(5))
        {
            t = t.AddSeconds(30); if (!plan.Due(t)) continue; checks.Add(t);
            if (t >= Back) { plan.Returned(t); returnedAt = t; break; }
            plan.NoAnswer(t);
        }
        Assert.NotNull(returnedAt); Assert.False(plan.Pending);
        Assert.InRange((returnedAt!.Value - Back).TotalMinutes, 0, 30);   // never later than one long interval after the server is back (here 2 minutes)
        Assert.Equal(new[] { 3, 8, 18, 38, 68, 98, 128, 158 }, checks.Select(c => (int)Math.Round((c - Down).TotalMinutes)).ToArray());   // 3, 5, 10, 20, then every 30 minutes: 8 checks in 2 h 38 min, not a beacon
    }

    [Theory]
    [InlineData(0.0, 0.75)]
    [InlineData(1.0, 1.25)]
    [InlineData(0.5, 1.0)]
    public void Every_wait_is_uneven_by_at_most_a_quarter(double rng, double factor)
    {
        var plan = Plan(rng); for (int n = 0; n < FailbackPlan.Schedule.Length + 2; n++) Assert.Equal(FailbackPlan.Schedule[Math.Min(n, FailbackPlan.Schedule.Length - 1)].TotalSeconds * factor, plan.Delay(n).TotalSeconds, 6);
    }

    [Fact]
    public void Only_a_failure_leave_of_the_pick_arms_the_way_back()
    {
        var plan = Plan();
        plan.MovedBy(Away, Down); Assert.False(plan.Pending);                     // a speed switch away from the pick: the person keeps what the app chose
        Assert.False(plan.LeftFailed(Away, Other, Down)); Assert.False(plan.Pending);   // a failed line that is not the pick
        Assert.True(plan.LeftFailed(Pick, Away, Down)); plan.LeftFailed(Away, Other, Down.AddMinutes(1)); Assert.True(plan.Pending); Assert.Equal(Other, plan.AwayOn);   // replacement to replacement: still waiting for the same pick
        Assert.Equal(Down, plan.Since);
        plan.MovedBy(Pick, Down.AddMinutes(2)); Assert.False(plan.Pending);     // any move that lands on the pick is the return
    }

    [Fact]
    public void Connecting_the_line_the_app_chose_keeps_the_wait_and_any_other_choice_is_a_new_pick()
    {
        var plan = Plan(); plan.LeftFailed(Pick, Away, Down);
        Assert.False(plan.PersonConnected(Away)); Assert.True(plan.Pending); Assert.Equal(Pick, plan.PickId);   // the app start or the big button reconnects the replacement: the pick is still waited for
        Assert.True(plan.PersonConnected(Other)); Assert.False(plan.Pending); Assert.Equal(Other, plan.PickId);   // the person chose another server: that is the pick now, nothing to return to
        var again = Plan(); again.LeftFailed(Pick, Away, Down); Assert.False(again.PersonConnected(Pick)); Assert.False(again.Pending);   // the person went back by hand
    }

    [Fact]
    public void A_return_that_fails_again_within_ten_minutes_goes_on_with_the_schedule_instead_of_starting_over()
    {
        var plan = Plan(); plan.LeftFailed(Pick, Away, Down); plan.NoAnswer(Down.AddMinutes(3)); plan.NoAnswer(Down.AddMinutes(8));
        var back = Down.AddMinutes(18); plan.Returned(back); Assert.False(plan.Pending);
        Assert.True(plan.LeftFailed(Pick, Away, back.AddMinutes(1)));   // the pick went silent again a minute after the return
        Assert.Equal(3, plan.Checks); Assert.Equal(Down, plan.Since); Assert.Equal(back.AddMinutes(1) + FailbackPlan.Schedule[3], plan.NextAt);   // the 4th step (20 min), and the 24 h count from the first leave
        var calm = Plan(); calm.LeftFailed(Pick, Away, Down); calm.Returned(Down.AddMinutes(3));
        calm.LeftFailed(Pick, Away, Down.AddMinutes(40)); Assert.Equal(0, calm.Checks); Assert.Equal(Down.AddMinutes(40), calm.Since);   // long after the return: a new episode
    }

    [Fact]
    public void The_wait_ends_after_a_day_and_survives_a_restart_within_it()
    {
        var plan = Plan(); plan.LeftFailed(Pick, Away, Down);
        Assert.False(plan.Expired(Down.AddHours(23))); Assert.True(plan.Expired(Down.AddHours(24))); Assert.False(plan.Due(Down.AddHours(25)));
        var restarted = new FailbackPlan(new FixedRandom(0.5)); restarted.Restore(Pick, Down, Away, Down.AddHours(2));
        Assert.True(restarted.Pending); Assert.Equal(Away, restarted.AwayOn); Assert.Equal(Down.AddHours(2) + FailbackPlan.Schedule[0], restarted.NextAt);
        var late = new FailbackPlan(); late.Restore(Pick, Down, Away, Down.AddHours(25)); Assert.False(late.Pending); Assert.Equal(Pick, late.PickId); Assert.Equal("", late.AwayOn);
        var none = new FailbackPlan(); none.Restore("", null, "", Down); Assert.False(none.Pending); Assert.False(none.LeftFailed(Pick, Away, Down));   // an install that never had a pick recorded
    }
}
