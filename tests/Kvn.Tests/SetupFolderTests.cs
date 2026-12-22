using Kvn.Services;
using Kvn.Swap;
using Xunit;
namespace Kvn.Tests;

/// The installer's rules about the chosen folder (owner 2026-12-22: the portable version is a mode of the installer). Folders on the real disk; the packed installer itself is walked by tools/win10_install_e2e.ps1 and win10_setup_wizard.ps1.
public sealed class SetupFolderTests : IDisposable
{
    readonly string _base = Path.Combine(Path.GetTempPath(), "kvn-folder-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { if (Directory.Exists(_base)) Directory.Delete(_base, true); }
    string Copy(string name, bool data) { var d = Path.Combine(_base, name); Directory.CreateDirectory(Path.Combine(d, "app")); File.WriteAllText(Path.Combine(d, AppSwap.LauncherName), "launcher"); if (data) Directory.CreateDirectory(Path.Combine(d, SetupFolder.DataDir)); return d; }

    [Fact]
    public void A_portable_copy_is_known_by_its_data_folder_and_a_registered_one_is_an_installed_copy_even_with_it()
    {
        string portable = Copy("a", true), ordinary = Copy("b", false);
        Assert.Equal(SetupFolder.Holds.PortableCopy, SetupFolder.Look(portable)); Assert.Equal(SetupFolder.Holds.InstalledCopy, SetupFolder.Look(ordinary)); Assert.Equal(SetupFolder.Holds.Nothing, SetupFolder.Look(Path.Combine(_base, "none")));
        Assert.Equal(SetupFolder.Holds.InstalledCopy, SetupFolder.Look(portable, null, portable + Path.DirectorySeparatorChar)); Assert.Equal(SetupFolder.Holds.PortableCopy, SetupFolder.Look(portable, null, ordinary));
    }

    [Fact]
    public void An_ordinary_copy_never_gets_a_data_folder_and_a_note_the_person_changed_stays()
    {
        var ordinary = Copy("b", false); Assert.Throws<InvalidOperationException>(() => SetupFolder.MakePortable(ordinary)); Assert.False(Directory.Exists(Path.Combine(ordinary, SetupFolder.DataDir)));
        var fresh = Path.Combine(_base, "stick", "Zapret KVN"); SetupFolder.MakePortable(fresh); var note = Path.Combine(fresh, SetupFolder.DataDir, "README.txt"); Assert.True(File.Exists(note));
        File.WriteAllText(note, "mine"); File.WriteAllText(Path.Combine(fresh, AppSwap.LauncherName), "launcher"); SetupFolder.MakePortable(fresh); Assert.Equal("mine", File.ReadAllText(note));
    }

    [Fact]
    public void The_offered_folder_is_beside_the_installer_and_never_an_installed_copy()
    {
        var downloads = Path.Combine(_base, "Downloads"); Directory.CreateDirectory(downloads); File.WriteAllText(Path.Combine(downloads, "ZapretKVN-Setup.exe"), "setup");
        Assert.Equal(Path.Combine(downloads, "Zapret KVN"), SetupFolder.OfferPortable(downloads));
        var portable = Copy("stick", true); Assert.Equal(portable, SetupFolder.OfferPortable(portable));   // the installer lies in a portable copy: that copy is updated
        var taken = Copy(Path.Combine("Downloads", "Zapret KVN"), false); Assert.Equal(taken + " Portable", SetupFolder.OfferPortable(downloads));
        Assert.Equal(@"E:\Zapret KVN", SetupFolder.Own(@"E:\")); Assert.Equal(@"E:\Zapret KVN", SetupFolder.Own("E:"));   // a stick: never its root
    }

    [Fact]
    public void The_sign_in_task_of_another_living_copy_is_not_ours_to_change()
    {
        string installed = Copy("installed", false), portable = Copy("portable", true); var ours = Autostart.DefaultTarget(Path.Combine(portable, "app")); var theirs = Path.Combine(installed, AppSwap.LauncherName);
        Assert.True(Autostart.IsAnotherCopy(theirs, ours)); Assert.False(Autostart.IsAnotherCopy(ours.Executable, ours)); Assert.False(Autostart.IsAnotherCopy(Path.Combine(portable, "app", "ZapretKVN.exe"), ours)); Assert.False(Autostart.IsAnotherCopy(null, ours));
        File.Delete(theirs); Assert.False(Autostart.IsAnotherCopy(theirs, ours));   // removed or moved: the task is stale, the start-up repair may take it
    }
}
