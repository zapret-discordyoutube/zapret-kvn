// Zapret KVN installer (owner 2026-12-21: «нормальный установщик, как у полноценной программы»; docs/design/install-update-1.0.md): a wizard (welcome, folder, options, progress, done), for ALL users (Program Files, HKLM, the common Start menu),
// laid over an existing copy FILE BY FILE (Kvn.Swap.PayloadInstall: same files stay, different ones are replaced, files the old version had and the new one does not go by name; nothing is ever deleted whole).
// A per-user copy of 0.9.x (%LocalAppData%\Programs, HKCU) is moved: the new copy goes to Program Files and the old one is removed by its own list of files.
// A PORTABLE copy (owner 2026-12-22, instead of a separate zip): the same files plus a `data` folder beside the launcher; no registry, no shortcuts, no sign-in task, and the installed copy is not touched.
// Silent mode (also what the app's own updater uses): ZapretKVN-Setup.exe /S [/DIR=C:\path] [/NODESKTOP] [/AUTOSTART] [/RUN] | /S /PORTABLE [/DIR=E:\Zapret KVN] [/RUN]
// Render mode (pictures of every page for the owner): ZapretKVN-Setup.exe --shot <folder>
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Kvn.Swap;
using Microsoft.Win32;

namespace Setup;

static class Program
{
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", LinkName = "Zapret KVN.lnk";
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0";
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Zapret KVN");

    static RegistryKey Machine() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    static string? LocationIn(RegistryKey hive)
    {
        try { using var k = hive.OpenSubKey(UninstallKey); var d = (k?.GetValue("InstallLocation") as string)?.Trim().TrimEnd('\\'); return d is { Length: > 3 } && File.Exists(Path.Combine(d, AppSwap.LauncherName)) ? d : null; }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }
    /// The copy installed for all users (this installer's own registration), or null.
    public static string? MachineDir() { using var m = Machine(); return LocationIn(m); }
    /// A per-user copy of the 0.9.x installer, or null.
    public static string? LegacyUserDir() => LocationIn(Registry.CurrentUser);
    public static bool AutostartIsOn() { try { return Kvn.Services.Autostart.IsRegistered(); } catch (Exception e) when (e is Kvn.Services.AutostartException or IOException or System.ComponentModel.Win32Exception) { return false; } }
    public static string CommonDesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), LinkName);
    static string UserDesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LinkName);
    public static long PayloadBytes() { using var res = Payload(); return res is null ? 0 : PayloadPack.Peek(res).Bytes; }
    /// The program: its file list, then all the files as one compressed stream (PayloadPack; owner 2026-12-21 «размер пакета жирный»).
    static Stream? Payload() => Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.kvnp");

    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        int shot = Array.IndexOf(args, "--shot"); if (shot >= 0 && shot + 1 < args.Length) { InstallerForm.Shoot(args[shot + 1]); return 0; }
        string? existing = MachineDir(), legacy = LegacyUserDir();
        string? dirArg = null; bool silent = false, run = false, desktopOff = false, autostartOn = false, portable = false;
        foreach (var a in args)
        {
            if (a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase)) dirArg = a[5..].Trim('"');
            else if (a.Equals("/NODESKTOP", StringComparison.OrdinalIgnoreCase)) desktopOff = true;
            else if (a.Equals("/AUTOSTART", StringComparison.OrdinalIgnoreCase)) autostartOn = true;
            else if (a.Equals("/RUN", StringComparison.OrdinalIgnoreCase)) run = true;
            else if (a.Equals("/PORTABLE", StringComparison.OrdinalIgnoreCase)) portable = true;
        }
        // the folder: what the command line says, else the copy installed for all users, else Program Files (a per-user 0.9.x copy is moved there)
        string beside = Path.GetDirectoryName(Environment.ProcessPath) ?? DefaultDir, portableDir = portable && dirArg is not null ? dirArg : OfferPortable(beside, existing, legacy);
        portable |= existing is null && legacy is null && dirArg is null && !silent && SetupFolder.Look(beside) == SetupFolder.Holds.PortableCopy;   // started from inside a portable copy: offer to update that one
        var dir = (portable ? null : dirArg) ?? existing ?? DefaultDir; bool update = existing is not null || legacy is not null;
        // an update keeps the person's choices: the desktop shortcut only if it is there, the autostart only if it is on (a fresh install offers both defaults)
        bool desktop = !desktopOff && (!update || File.Exists(CommonDesktopLink) || File.Exists(UserDesktopLink)), autostart = autostartOn || update && AutostartIsOn();
        if (silent)
        {
            try { if (portable) InstallPortable(dir = portableDir.TrimEnd('\\'), null); else Install(dir, desktop, autostart, null); if (run) Start(dir); return 0; }
            catch (Exception e) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "zapretkvn-setup-error.txt"), e.ToString()); return 1; }
        }
        Application.Run(new InstallerForm(dir, portableDir, portable, desktop, autostart, update, legacy is not null && existing is null));
        return 0;
    }

    public static void Start(string dir) => Process.Start(new ProcessStartInfo(Path.Combine(dir, AppSwap.LauncherName)) { UseShellExecute = true, WorkingDirectory = dir });

    /// Never a reason not to start: a folder that cannot be listed gives the plain default.
    static string OfferPortable(string beside, string? existing, string? legacy)
    {
        try { return SetupFolder.OfferPortable(beside, existing, legacy); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Zapret KVN Portable"); }
    }
    static void CloseRunning(params string?[] folders)
    {
        foreach (var p in Process.GetProcessesByName("ZapretKVN"))
        {
            try { var path = p.MainModule?.FileName ?? ""; if (folders.Any(f => f is not null && path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))) { p.Kill(true); p.WaitForExit(5000); } } catch { }
        }
    }
    static void CopyFiles(string dir, IProgress<(int Percent, string Text)>? progress) { using var res = Payload() ?? throw new InvalidOperationException("В установщике нет данных программы."); PayloadInstall.InstallPacked(dir, res, progress); }

    /// The portable copy: its folder and nothing else. Only a program running from that folder is closed; an installed copy keeps running and keeps its registration, shortcuts and settings.
    public static void InstallPortable(string dir, IProgress<(int Percent, string Text)>? progress)
    {
        SetupFolder.MakePortable(dir, MachineDir(), LegacyUserDir());
        progress?.Report((2, "Закрытие программы…")); CloseRunning(dir);
        CopyFiles(dir, progress); progress?.Report((100, "Готово"));
    }

    public static void Install(string dir, bool desktop, bool autostart, IProgress<(int Percent, string Text)>? progress)
    {
        progress?.Report((2, "Закрытие программы…"));
        string? legacy = LegacyUserDir(); bool legacyHere = legacy is not null && string.Equals(Path.GetFullPath(legacy).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (legacyHere) legacy = null;   // the per-user copy is updated where it is (the app's own updater runs this installer with /DIR= its folder): only its HKCU entry goes, below
        CloseRunning(dir, legacy); CopyFiles(dir, progress);
        progress?.Report((92, "Ярлыки и регистрация…"));
        var exe = Path.Combine(dir, AppSwap.LauncherName);
        if (legacy is not null) { progress?.Report((93, "Перенос прежней копии…")); AppSwap.RescueUserFiles(AppSwap.AppPath(legacy), AppSwap.AppPath(dir)); RemoveLegacy(legacy); }
        else if (legacyHere) { try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { } }   // one entry in «Приложения», the HKLM one
        foreach (var lnk in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), LinkName), UserDesktopLink }) OwnFiles.TryDeleteFile(lnk);   // the per-user shortcuts of 0.9.x: the common ones replace them
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), LinkName), exe, dir);
        if (desktop) Shortcut(CommonDesktopLink, exe, dir); else OwnFiles.TryDeleteFile(CommonDesktopLink);
        using (var m = Machine()) using (var k = m.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "Zapret KVN"); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "Zapret"); k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayIcon", exe); k.SetValue("UninstallString", $"\"{exe}\" --uninstall"); k.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --silent");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(OwnFiles.ReadLedger(dir).Select(f => Path.Combine(dir, f)).Where(File.Exists).Sum(f => new FileInfo(f).Length) / 1024), RegistryValueKind.DWord);
        }
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKey, true); k?.DeleteValue("ZapretKVN", false); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }   // the 0.9.x Run entry never worked for an elevated app
        try { LinkSchemes.Register(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }   // links that open the program; the program writes them again at its start
        progress?.Report((96, "Автозапуск…"));
        // the app's own sign-in task (the same code the app uses), pointed at this launcher; the app's setting is told through update\autostart.txt so it agrees at the next start
        try { var target = new Kvn.Services.Autostart.Target(exe, "--tray", dir); if (autostart) Kvn.Services.Autostart.Enable(target); else Kvn.Services.Autostart.Disable(); }
        catch (Exception e) when (e is Kvn.Services.AutostartException or IOException or System.ComponentModel.Win32Exception) { }
        Directory.CreateDirectory(Path.Combine(dir, AppSwap.UpdateDir)); File.WriteAllText(Path.Combine(dir, AppSwap.UpdateDir, "autostart.txt"), autostart ? "on" : "off");
        progress?.Report((100, "Готово"));
    }

    /// The per-user copy of the 0.9.x installer: its files (by its list, or the launcher and `app\`), its update leftovers and its registration go; anything else in its folder stays, and the folder goes only if it is empty.
    static void RemoveLegacy(string legacy)
    {
        var ledger = OwnFiles.ReadLedger(legacy).ToList();
        if (ledger.Count == 0) { ledger.AddRange(AppSwap.KnownRootFiles); var app = AppSwap.AppPath(legacy); if (Directory.Exists(app)) ledger.AddRange(Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(legacy, f))); }
        OwnFiles.DeleteFiles(legacy, ledger);
        foreach (var own in new[] { AppSwap.App, AppSwap.UpdateDir, AppSwap.Prev, AppSwap.Bad }) OwnFiles.DeleteTree(Path.Combine(legacy, own), legacy);
        OwnFiles.DeleteFiles(legacy, new[] { AppSwap.LauncherName + ".old", AppSwap.LauncherName + ".new" }); OwnFiles.TryRemoveEmptyDir(legacy);
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    static void Shortcut(string lnk, string target, string workDir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!); ShellLink.Create(lnk, target, workDir, "Zapret KVN");
    }
}
