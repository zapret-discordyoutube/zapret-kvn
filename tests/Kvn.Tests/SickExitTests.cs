using Kvn.Outage; using Kvn.Services; using Xunit;
namespace Kvn.Tests;

/// The three cases of the Android SickExitTest: the shape of the attacks of 2026-12-29 (video, Google and Cloudflare silent, one site always answers, an old download goes on).
public class SickExitTests
{
    const long Start = 1_798_572_000_000; static LineFlow Flow(int id, string site, long at, long down) => new(id.ToString(), site + ":443", Start + at, 0, 700, down);
    static readonly LineFlow[] Attack = { Flow(1, "rr3---sn-gvnuxaxjvh.googlevideo.com", 1_000, 0), Flow(2, "rr5---sn-gvnuxaxjvh.googlevideo.com", 1_200, 0), Flow(3, "i.ytimg.com", 1_500, 0), Flow(4, "www.google.com", 2_000, 0), Flow(5, "1.1.1.1", 2_200, 0), Flow(6, "9.9.9.9", 2_300, 4_000), Flow(7, "9.9.9.9", 5_000, 4_000) };

    [Fact]
    public void An_exit_that_loses_most_new_connections_is_an_alarm_although_something_is_answered()
    {
        var rule = new SickExit(); Assert.Null(rule.Observe(Attack, Start + 5_500)); var alarm = rule.Observe(Attack, Start + 8_000);
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, alarm?.Waiting); Assert.Equal(4, alarm!.Destinations); Assert.Null(rule.Observe(Attack, Start + 12_000));   // once in ten minutes
        var silent = new SilentLine(); silent.Observe(Attack, Start + 5_500); Assert.Null(silent.Observe(Attack, Start + 8_000));
    }

    [Fact]
    public void One_site_with_many_names_a_few_losses_and_a_long_gap_are_none()
    {
        static SilentLineAlarm? Twice(LineFlow[] flows) { var rule = new SickExit(); rule.Observe(flows, Start + 5_000); return rule.Observe(flows, Start + 9_000); }
        Assert.Null(Twice(Enumerable.Range(1, 8).Select(n => Flow(n, $"rr{n}---sn-x.googlevideo.com", 1_000 + n, 0)).ToArray())); Assert.Null(Twice(Attack.Concat(Enumerable.Range(10, 11).Select(n => Flow(n, $"site{n}.example", 3_000, 9_000))).ToArray()));
        var after = new SickExit(); after.Observe(Attack, Start + 3_000); Assert.Null(after.Observe(Array.Empty<LineFlow>(), Start + 40_000)); Assert.NotNull(after.Observe(Attack.Select(f => f with { CreatedAt = f.CreatedAt + 40_000 }).ToArray(), Start + 48_000));
    }

    [Theory]
    [InlineData("i.ytimg.com:443", "ytimg.com")]
    [InlineData("142.250.1.5:443", "142.250.1")]
    [InlineData("Example.org", "example.org")]
    public void The_site_of_an_address(string destination, string site) => Assert.Equal(site, SickExit.SiteOf(destination));

    [Fact]
    public void A_line_kept_out_for_an_hour_stays_out_after_an_ordinary_failure() { var book = new LineBook(); var now = DateTime.UtcNow; book.KeepOut("a", now + SickExit.Out); book.NoteFailure("a", now); Assert.True(book.InBackoff("a", now.AddMinutes(59))); Assert.False(book.InBackoff("a", now.AddMinutes(61))); }
}
