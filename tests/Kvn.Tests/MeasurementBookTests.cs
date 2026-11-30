using Kvn.Services.Measurements;
using Xunit;
namespace Kvn.Tests;

/// The measurement store: the hour limit, the stability of a server, the history that survives a restart, and the merging of old samples that drops nothing. The servers are the REAL ones of the test person's subscription (their real ids come from the real import).
public class MeasurementBookTests
{
    static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    static string File_() => Path.Combine(Path.GetTempPath(), "kvn-book-" + Guid.NewGuid().ToString("N")[..8] + ".json");
    static List<string> RealIds() => RealData.ImportAll().Select(x => Kvn.Services.Library.IdOf(x.node)).Distinct().ToList();

    [RealDataFact]
    public void A_server_is_measured_at_most_once_an_hour_and_the_limit_survives_a_restart()
    {
        var id = RealIds()[0]; var now = T0; var path = File_(); var book = new MeasurementBook(path, () => now);
        Assert.True(book.Due(id, MeasureKind.Ping)); book.Add(id, MeasureKind.Ping, 120, true, "direct");
        Assert.False(book.Due(id, MeasureKind.Ping)); Assert.True(book.Due(id, MeasureKind.Speed));   // ping and speed have their own clocks
        now = T0.AddMinutes(59); Assert.False(book.Due(id, MeasureKind.Ping)); now = T0.AddMinutes(61); Assert.True(book.Due(id, MeasureKind.Ping));
        book.Add(id, MeasureKind.Ping, 0, false, "direct"); now = T0.AddMinutes(100); Assert.False(book.Due(id, MeasureKind.Ping));   // a check that got no answer counts too: a dead server is not knocked at every minute
        book.Save(); var again = new MeasurementBook(path, () => T0.AddMinutes(100)); again.Load(); Assert.False(again.Due(id, MeasureKind.Ping)); Assert.Equal(2, again.History(id, MeasureKind.Ping).Count);
    }

    [RealDataFact]
    public void Stability_follows_the_sessions_of_the_last_week_and_calls_a_server_that_dies_within_minutes_bad()
    {
        var ids = RealIds(); var steady = ids[0]; var burpy = ids[1]; var now = T0; var book = new MeasurementBook(null, () => now);
        int hoursAgo = 0; foreach (var minutes in new[] { 95, 180, 240 }) book.Add(steady, new Sample(T0.AddHours(-(++hoursAgo * 5)).ToUnixTime(), MeasureKind.Session, minutes * 60, true, "", "user"));   // three long sessions in the last days
        foreach (var m in new[] { 9, 11, 10, 40 }) book.Add(burpy, new Sample(T0.AddHours(-m).ToUnixTime(), MeasureKind.Session, m * 60, true, "", m == 40 ? "user" : "lost"));
        Assert.Equal(("good", 3, 0), (book.Stability(steady).Kind, book.Stability(steady).Sessions, book.Stability(steady).Short));
        var b = book.Stability(burpy); Assert.Equal("bad", b.Kind); Assert.Equal(3, b.Short); Assert.Equal("none", book.Stability(ids[2]).Kind);
        book.Add(steady, new Sample(T0.AddDays(-9).ToUnixTime(), MeasureKind.Session, 3, true, "", "lost")); Assert.Equal(3, book.Stability(steady).Sessions);   // a session of 3 s and one older than a week are not counted
    }

    [RealDataFact]
    public void Old_samples_are_merged_into_days_and_nothing_is_lost_in_the_count()
    {
        var id = RealIds()[0]; var now = T0; var book = new MeasurementBook(null, () => now);
        for (int day = 20; day >= 0; day--) for (int k = 0; k < 3; k++) book.Add(id, new Sample(T0.AddDays(-day).AddHours(-k).ToUnixTime(), MeasureKind.Ping, 100 + day * 2 + k, k != 2, "direct"));
        int total = book.Count(id); Assert.Equal(63, total); int merged = book.Compact(); Assert.True(merged > 0);
        Assert.Equal(total, book.Count(id));                                                        // raw + aggregated = everything that was ever added
        var days = book.Days(id, MeasureKind.Ping); Assert.NotEmpty(days); Assert.All(days, d => Assert.True(d.Min <= d.Median && d.Median <= d.Max && d.OkN <= d.N));
        Assert.True(book.History(id, MeasureKind.Ping).All(s => s.T >= T0.AddDays(-14).ToUnixTime() - 1));   // what stays raw is the last two weeks
    }
}
file static class TimeExt { public static long ToUnixTime(this DateTime t) => new DateTimeOffset(t).ToUnixTimeSeconds(); }
