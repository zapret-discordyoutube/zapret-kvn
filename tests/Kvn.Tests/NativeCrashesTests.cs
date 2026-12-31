using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// Crashes Windows wrote down, on the real Application journal of the test machine (three events of 2026-12-22, `wevtutil … /f:xml`, unchanged).
public class NativeCrashesTests
{
    static readonly string Xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "native_crash_events.xml"));
    const string Exe = @"C:\Users\privacy\kvn-next-share\app\winui\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ZapretKVN.exe";
    static readonly DateTimeOffset Before = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Only_the_crashes_of_this_program_file_count_oldest_first()
    {
        var found = NativeCrashes.Parse(Xml, Exe.ToUpperInvariant(), Before); Assert.Equal(2, found.Count); Assert.True(found[0].At < found[1].At);
        Assert.Equal("0.9.0", found[1].AppVersion);   // told by the next start, which is often a newer version
        Assert.Equal(("CoreMessaging.dll", "10.0.19041.5915", "c0000602", "72e16", "0.9.0.0"), (found[1].Module, found[1].ModuleVersion, found[1].Exception, found[1].Offset, found[1].Version));
        Assert.Empty(NativeCrashes.Parse(Xml, @"C:\Program Files\ZapretKVN\app\ZapretKVN.exe", Before));
    }

    [Fact]
    public void A_crash_already_told_is_not_told_again() { var all = NativeCrashes.Parse(Xml, Exe, Before); Assert.Single(NativeCrashes.Parse(Xml, Exe, all[0].At)); Assert.Empty(NativeCrashes.Parse(Xml, Exe, all[1].At)); }

    [Fact]
    public void The_code_is_one_the_report_contract_takes()
    {
        var c = NativeCrashes.Parse(Xml, Exe, Before)[0]; Assert.Equal("crash:native_c0000602_CoreMessaging.dll_72e16", c.Code); Assert.True(AppErrors.IsValid(new AppError(AppErrors.StepCrash, c.Code)));
    }

    /// The longest module name of the package (Windows App SDK): the code fits the contract and keeps the offset.
    [Fact]
    public void A_long_module_name_is_cut_and_the_place_stays()
    {
        var c = NativeCrashes.Parse(Xml, Exe, Before)[0] with { Module = "Microsoft.WindowsAppRuntime.Bootstrap.dll", Exception = "c0000005", Offset = "1a2b3c4d" };
        Assert.Equal("crash:native_c0000005_Microsoft.WindowsAppRuntime.Bootstrap.d_1a2b3c4d", c.Code); Assert.Equal("crash:".Length + 64, c.Code.Length); Assert.True(AppErrors.IsValid(new AppError(AppErrors.StepCrash, c.Code)));
    }

    /// A real event of a process that ended outside any module: Windows names it «unknown» and gives a bare address, another one at each start.
    [Fact]
    public void A_crash_outside_any_module_has_one_code()
    {
        var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "native_crash_unknown.xml"));
        Assert.Equal("crash:native_80131623_unknown", Assert.Single(NativeCrashes.Parse(xml, Exe, Before)).Code);
    }

    [Fact]
    public void A_journal_that_cannot_be_read_gives_nothing() { Assert.Empty(NativeCrashes.Parse("", Exe, Before)); Assert.Empty(NativeCrashes.Parse(Xml[..^20], Exe, Before)); }

    /// The real journal of this machine: the call works, and the second look tells nothing new.
    [Fact]
    public void The_real_journal_is_read_once()
    {
        var state = Path.Combine(Path.GetTempPath(), "kvn-native-" + Guid.NewGuid().ToString("N"), "seen.txt"); var now = DateTimeOffset.UtcNow;
        try { NativeCrashes.TakeNew(state, Exe, now); Assert.Empty(NativeCrashes.TakeNew(state, Exe, now)); } finally { try { Directory.Delete(Path.GetDirectoryName(state)!, true); } catch (IOException) { } }
    }
}
