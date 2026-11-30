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
    [InlineData("hipolyak." + Zone, "lines-example")]   // three labels: the second one, as in the Python rule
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
    public async Task The_naive_start_wait_is_short_only_while_another_line_can_be_tried()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-lf2-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var lib = new Library(new StateStore(Path.Combine(d, "state.dat")), new SubscriptionService());
        foreach (var source in new[] { "vless", "hysteria2" }) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        var paths = new AppPaths(d, Path.Combine(d, "data")); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var settings = new SupervisorSettings();
        using var sup = new ConnectionSupervisor(svc, lib, () => settings) { NetworkPoll = TimeSpan.FromMinutes(5) }; var first = lib.State.Servers[0];
        Assert.NotNull(svc.ShortStart); Assert.True(svc.ShortStart!(first));                                                          // another line exists: the line that answers nothing is left in seconds
        foreach (var other in lib.State.Servers.Skip(1)) sup.Book.NoteFailure(other.Id, DateTime.UtcNow);
        Assert.False(svc.ShortStart!(first));                                                                                         // every other line is in back-off: the full wait, nothing to go on with
        settings = new SupervisorSettings(AutoSwitch: false); Assert.False(svc.ShortStart!(first));                                    // automatic switching off: the full wait
        Assert.True(LineFailover.StartReady < Kvn.Cores.ConnectionSession.DefaultNaiveReadyWait); Assert.True(LineFailover.StartReadyAmnezia < Kvn.Cores.ConnectionSession.DefaultAmneziaHandshakeWait); Assert.True(LineFailover.StartReadyAmnezia > LineFailover.StartReady);
    }
}

public class SwitchToastTests
{
    [Theory]
    [InlineData("линия молчит: нет ответа через туннель", "Hipofinki · Rufristal", "Линия не ответила за 5 с. Подключаюсь к «Hipofinki · Rufristal»")]
    [InlineData("сервер не поднимается", "Tinaveve · Timentry", "Сервер не поднялся. Подключаюсь к «Tinaveve · Timentry»")]
    [InlineData("умная проверка скорости", "Hipolyak · VLESS WS · TLS · V22", "Переключено на «Hipolyak · VLESS WS · TLS · V22»")]
    public void The_person_is_told_why_the_app_left_a_line_with_the_real_names_of_the_rows(string why, string name, string expected) => Assert.Equal(expected, Kvn.Core.MainVM.SwitchToastText(why, name));
}
