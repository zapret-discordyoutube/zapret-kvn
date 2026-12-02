using Kvn.Core;
using Kvn.Services.Measurements;
using Xunit;
namespace Kvn.Tests;

/// A measured ping must never vanish without a reason (found with the Android session, 2026-12-02). The rules are pure; the book is the real measurement book.
public class PingFreshnessTests
{
    [Fact]
    public void Ages_are_written_plainly()
    {
        Assert.Equal("только что", PingFreshness.Ago(TimeSpan.FromSeconds(20))); Assert.Equal("7 мин назад", PingFreshness.Ago(TimeSpan.FromMinutes(7)));
        Assert.Equal("3 ч назад", PingFreshness.Ago(TimeSpan.FromHours(3))); Assert.Equal("5 дн назад", PingFreshness.Ago(TimeSpan.FromDays(5)));
        Assert.Equal("последний ответ 142 мс, 7 мин назад", PingFreshness.LastGoodNote(142, TimeSpan.FromMinutes(7))); Assert.Equal("", PingFreshness.LastGoodNote(9999, TimeSpan.FromMinutes(7))); Assert.Equal("", PingFreshness.LastGoodNote(null, null));
    }

    [Fact]
    public void A_long_silent_streak_stops_a_pass_and_any_answer_restarts_the_count()
    {
        var s = new SilentStreak(); for (int i = 0; i < PingFreshness.SilentStreakStops - 1; i++) Assert.False(s.Note(false));
        Assert.True(s.Note(false), "the last silent server of the streak stops the pass"); Assert.False(s.Note(false), "the count starts over after a stop");
        for (int i = 0; i < PingFreshness.SilentStreakStops - 2; i++) s.Note(false); Assert.False(s.Note(true)); for (int i = 0; i < PingFreshness.SilentStreakStops - 1; i++) Assert.False(s.Note(false));   // an answer in between resets it
    }

    [Fact]
    public void The_measurement_book_keeps_the_last_good_answer_after_later_failures()
    {
        var book = new MeasurementBook(); const string id = "srv-1";
        book.Add(id, MeasureKind.Ping, 138, true, "direct"); book.Add(id, MeasureKind.Ping, 142, true, "direct"); book.Add(id, MeasureKind.Ping, 0, false, "direct", "no answer"); book.Add(id, MeasureKind.Ping, 0, false, "direct", "no answer");
        Assert.Equal(142, book.LastGood(id, MeasureKind.Ping)!.Value); Assert.False(book.Last(id, MeasureKind.Ping)!.Ok);
        Assert.Null(book.LastGood("never-answered", MeasureKind.Ping));
    }
}
