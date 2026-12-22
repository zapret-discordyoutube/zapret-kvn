using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

public class StartGuardTests
{
    static StartGuard.State Die(StartGuard.State? last) => StartGuard.Begin(last, "1.0.4");   // a start after which nothing more was written

    [Fact]
    public void After_a_start_that_died_the_next_one_is_simple_then_the_full_one_is_tried_once()
    {
        var full = StartGuard.Begin(null, "1.0.4"); Assert.False(full.Simple);
        var simple = Die(full); Assert.True(simple.Simple);
        var again = StartGuard.Begin(StartGuard.Lived(simple), "1.0.4"); Assert.False(again.Simple);
        var kept = Die(again); Assert.True(kept.Simple); Assert.True(StartGuard.Begin(StartGuard.Lived(kept), "1.0.4").Simple);   // the second failure: simple until the next version
        Assert.False(StartGuard.Begin(kept, "1.0.5").Simple);
    }

    [Fact]
    public void A_start_that_lived_or_was_closed_by_the_person_is_no_failure()
    {
        var full = StartGuard.Begin(null, "1.0.4"); Assert.False(StartGuard.Begin(StartGuard.Lived(full), "1.0.4").Simple); Assert.False(StartGuard.Begin(StartGuard.Ended(full), "1.0.4").Simple);
        Assert.Equal(0, StartGuard.Lived(StartGuard.Begin(StartGuard.Lived(Die(full)), "1.0.4")).Fails);   // the full start lives again: forgotten
    }

    [Fact]
    public void A_simple_start_that_dies_stays_simple() { var simple = Die(StartGuard.Begin(null, "1.0.4")); Assert.True(Die(simple).Simple); Assert.Equal(1, Die(simple).Fails); }

    [Fact]
    public void The_state_goes_through_the_file_and_a_damaged_file_is_a_first_start()
    {
        var f = Path.Combine(Path.GetTempPath(), "kvn-guard-" + Guid.NewGuid().ToString("N") + ".json");
        try { var s = Die(StartGuard.Begin(null, "1.0.4")); StartGuard.Write(f, s); Assert.Equal(s, StartGuard.Read(f)); File.WriteAllText(f, "{"); Assert.Null(StartGuard.Read(f)); } finally { File.Delete(f); }
    }

    /// Icons are read from the program files themselves: real programs of this Windows.
    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")] [InlineData(@"C:\Windows\System32\cmd.exe")] [InlineData(@"C:\Windows\regedit.exe")]
    public void The_icon_of_a_real_program_is_a_picture(string exe)
    {
        var png = ExeIcon.Png(exe); Assert.NotNull(png); Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png![..4]); Assert.True(png.Length > 500, png.Length + " bytes");
    }
    [Fact] public void A_file_without_an_icon_gives_none() { Assert.Null(ExeIcon.Png(@"C:\Windows\win.ini")); Assert.Null(ExeIcon.Png(@"C:\no\such.exe")); }

    [Fact]
    public void Single_window_errors_do_not_end_the_program_a_flood_does()
    {
        var w = new WindowFaults(); var t = new DateTime(2026, 12, 22, 18, 0, 0); for (int i = 0; i < 20; i++) Assert.True(w.GoOn(t.AddSeconds(3 * i)));
        t = t.AddMinutes(5); for (int i = 0; i < WindowFaults.Most; i++) Assert.True(w.GoOn(t)); Assert.False(w.GoOn(t));
    }
}
