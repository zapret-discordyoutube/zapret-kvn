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
    }

    [Fact]
    public void A_silent_server_says_when_it_last_answered_with_the_words_of_the_Android_app()
    {   // the exact words agreed with the Android session on 2026-12-02
        Assert.Equal("не отвечает · ответил 12 мин назад", PingFreshness.FailureNote(TimeSpan.FromMinutes(12), TimeSpan.FromSeconds(30)));
        Assert.Equal("не отвечал 8 мин назад", PingFreshness.FailureNote(TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(8)));   // an old failure is history
        Assert.Equal("не отвечает", PingFreshness.FailureNote(null, TimeSpan.FromMinutes(1)));   // never answered
    }

    [Fact]
    public void The_hint_about_servers_that_answered_before_needs_three_of_them_and_more_than_the_answering_ones()
    {
        Assert.Equal("", PingFreshness.SilentTogetherHint(2, 0)); Assert.Equal("", PingFreshness.SilentTogetherHint(3, 3)); Assert.Equal("", PingFreshness.SilentTogetherHint(3, 5));
        var hint = PingFreshness.SilentTogetherHint(4, 1);
        Assert.Equal("Серверы, отвечавшие раньше, молчат сейчас (4): похоже, сервер или провайдер ограничил запросы с вашего адреса, либо пропала сеть. Подождите несколько минут, повторная проверка продолжит с непроверенных", hint);
    }

    [Fact]
    public void A_long_silent_streak_stops_a_pass_and_any_answer_restarts_the_count()
    {
        var s = new SilentStreak(); for (int i = 0; i < PingFreshness.SilentStreakStops - 1; i++) Assert.False(s.Note(false));
        Assert.True(s.Note(false), "the last silent server of the streak stops the pass"); Assert.False(s.Note(false), "the count starts over after a stop");
        for (int i = 0; i < PingFreshness.SilentStreakStops - 2; i++) s.Note(false); Assert.False(s.Note(true)); for (int i = 0; i < PingFreshness.SilentStreakStops - 1; i++) Assert.False(s.Note(false));   // an answer in between resets it
    }

    [Fact]
    public void Dead_domains_do_not_stop_a_real_pass()
    {
        // the real pass of 2026-12-21 (owner's PC): it stopped itself after the 8th dead domain in a row of measured results while the live connection answered every round
        var results = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "corpus", "mass-check-owner-pc-2026-12-21.real.txt")).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(221, results.Count); Assert.Equal(26, results.Count(r => r == "name_missing"));
        static (string State, string Reason) Of(string code) => code switch { "ok" => (Kvn.Cores.ProbeResult.Ok, ""), "name_missing" => (Kvn.Cores.ProbeResult.NoAnswer, Kvn.Cores.LatencyProbe.NameMissing), _ => (Kvn.Cores.ProbeResult.Unmeasured, "") };
        int StopsAt(Func<string, string, bool> answered)
        {
            var s = new SilentStreak(); for (int i = 0; i < results.Count; i++) { var (state, reason) = Of(results[i]); if (state is Kvn.Cores.ProbeResult.Ok or Kvn.Cores.ProbeResult.NoAnswer && s.Note(answered(state, reason))) return i; } return -1;
        }
        Assert.Equal(results.Count - 1, StopsAt((state, _) => state == Kvn.Cores.ProbeResult.Ok));   // the old rule: the last result of the file is the one that stopped the pass
        Assert.Equal(-1, StopsAt(SilentStreak.ProvesNetwork));   // the new one: a resolver that answers «no such name» proves the network, the pass goes on
        Assert.False(SilentStreak.ProvesNetwork(Kvn.Cores.ProbeResult.NoAnswer, "сервер не ответил за 8 с"), "plain silence still counts");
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
