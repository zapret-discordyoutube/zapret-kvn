using Kvn.Outage;
using Xunit;
namespace Kvn.Tests;

/// The numbers are measured ones: a voice call is about 50 packets of 80 bytes a second each way, a silent tunnel of the owner's PC sends some hundred bytes in half a minute.
public class QuietMomentTests
{
    static (QuietMoment Rule, long Now) Run(int seconds, Func<int, double> bytesPerSecond, QuietMoment? rule = null, long from = 1_000_000)
    {
        rule ??= new(); long now = from; for (int i = 0; i <= seconds; i++, now += 1000) rule.Note(bytesPerSecond(i), now); return (rule, now - 1000);
    }

    [Fact]
    public void A_call_is_never_a_quiet_moment_and_the_minute_after_it_is()
    {
        var (rule, now) = Run(600, _ => 8_000); Assert.False(rule.Quiet(now)); (rule, now) = Run(30, _ => 20, rule, now + 1000); Assert.False(rule.Quiet(now)); (rule, now) = Run(35, _ => 20, rule, now + 1000); Assert.True(rule.Quiet(now));
    }

    /// The checks of a fresh line: a small request through the tunnel every second and a half and a question to its DNS.
    [Fact]
    public void The_checks_of_the_app_itself_are_quiet_and_the_thinnest_call_is_not() { var (rule, now) = Run(61, _ => 1_300); Assert.True(rule.Quiet(now)); (rule, now) = Run(61, _ => 5_000); Assert.False(rule.Quiet(now)); }

    [Fact]
    public void A_silent_desktop_is_quiet_and_one_page_ends_it() { var (rule, now) = Run(61, i => i % 30 == 0 ? 900 : 0); Assert.True(rule.Quiet(now)); rule.Note(500_000, now + 1000); Assert.False(rule.Quiet(now + 1000)); }

    [Fact]
    public void What_is_not_known_is_not_quiet()
    {
        var rule = new QuietMoment(); Assert.False(rule.Quiet(0)); long now; (rule, now) = Run(30, _ => 0); Assert.False(rule.Quiet(now)); (rule, now) = Run(61, _ => 0); Assert.True(rule.Quiet(now));
        Assert.False(rule.Quiet(now + QuietMoment.MaxGapMs + 1)); rule.Note(0, now + 60_000); Assert.False(rule.Quiet(now + 60_000));   // the computer slept
    }
}
