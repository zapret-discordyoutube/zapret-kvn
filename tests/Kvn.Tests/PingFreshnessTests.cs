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
        Assert.Equal("Серверы, отвечавшие раньше, молчат сейчас (4). Так бывает при белых списках, без сети или когда сервер или провайдер ограничил запросы с вашего адреса", hint);
    }

    [Fact]
    public void A_dead_domain_of_a_real_pass_proves_the_network_and_plain_silence_does_not()
    {
        // the real pass of 2026-12-21 (owner's PC): 26 servers whose names are gone, while the live connection answered every round
        var results = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "corpus", "mass-check-owner-pc-2026-12-21.real.txt")).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(221, results.Count); Assert.Equal(26, results.Count(r => r == "name_missing" && NetworkProof.Of(Kvn.Cores.ProbeResult.NoAnswer, Kvn.Cores.LatencyProbe.NameMissing)));
        Assert.True(NetworkProof.Of(Kvn.Cores.ProbeResult.Ok, "")); Assert.False(NetworkProof.Of(Kvn.Cores.ProbeResult.NoAnswer, "сервер не ответил за 8 с"));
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
