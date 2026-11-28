// Zapret KVN installer: one window (folder, shortcuts, autostart), progress, "Apps & features" registration.
// Silent mode (also what the app's own updater uses): ZapretKVN-Setup.exe /S [/DIR=C:\path] [/NODESKTOP] [/AUTOSTART] [/RUN]
// Over an existing installation the folder, the autostart entry and the desktop shortcut are kept as they are, unless the command line says otherwise; /RUN starts the program when the work is done.
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;

namespace Setup;

static class Program
{
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0";
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Zapret KVN");

    /// The folder of the installation that is already there (the uninstall entry the installer wrote last time), or null when the program is not installed or the folder is gone.
    public static string? ExistingDir()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallKey); var d = (k?.GetValue("InstallLocation") as string)?.Trim().TrimEnd('\\');
            return d is { Length: > 3 } && File.Exists(Path.Combine(d, "ZapretKVN.exe")) ? d : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }
    public static bool AutostartIsOn() { try { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("ZapretKVN") is string { Length: > 0 }; } catch (Exception e) when (e is System.Security.SecurityException or IOException) { return false; } }
    public static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Zapret KVN.lnk");

    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var existing = ExistingDir();
        string? dirArg = null; bool silent = false, run = false, desktopOff = false, autostartOn = false;
        foreach (var a in args)
        {
            if (a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase)) dirArg = a[5..].Trim('"');
            else if (a.Equals("/NODESKTOP", StringComparison.OrdinalIgnoreCase)) desktopOff = true;
            else if (a.Equals("/AUTOSTART", StringComparison.OrdinalIgnoreCase)) autostartOn = true;
            else if (a.Equals("/RUN", StringComparison.OrdinalIgnoreCase)) run = true;
        }
        // the folder: what the command line says, else where the program already is, else the default one
        var dir = dirArg ?? existing ?? DefaultDir;
        // an update keeps the user's choices: the desktop shortcut only if it is there, the autostart only if it is on (a fresh install offers both defaults)
        bool desktop = !desktopOff && (existing is null || File.Exists(DesktopLink)), autostart = autostartOn || (existing is not null && AutostartIsOn());
        if (silent)
        {
            try { Install(dir, desktop, autostart, null); if (run) Process.Start(new ProcessStartInfo(Path.Combine(dir, "ZapretKVN.exe")) { UseShellExecute = false, WorkingDirectory = dir }); return 0; }
            catch (Exception e) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "zapretkvn-setup-error.txt"), e.ToString()); return 1; }
        }
        Application.Run(new InstallerForm(dir, desktop, autostart, existing is not null));
        return 0;
    }

    public static void Install(string dir, bool desktop, bool autostart, IProgress<(int pct, string text)>? progress)
    {
        progress?.Report((2, "Подготовка…"));
        foreach (var p in Process.GetProcessesByName("ZapretKVN")) { try { if (p.MainModule?.FileName?.StartsWith(dir, StringComparison.OrdinalIgnoreCase) == true) { p.Kill(true); p.WaitForExit(5000); } } catch { } }
        Directory.CreateDirectory(dir);
        var app = Path.Combine(dir, "app"); if (Directory.Exists(app)) { try { Directory.Delete(app, true); } catch { Thread.Sleep(800); Directory.Delete(app, true); } }
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip") ?? throw new InvalidOperationException("В установщике нет данных программы.");
        using var zip = new ZipArchive(res, ZipArchiveMode.Read);
        int n = zip.Entries.Count, i = 0;
        foreach (var e in zip.Entries)
        {
            i++; if (e.FullName.EndsWith('/') || e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase)) continue;   // the "data" folder is for the portable build only
            var target = Path.GetFullPath(Path.Combine(dir, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); e.ExtractToFile(target, true);
            if (i % 12 == 0) progress?.Report((5 + (int)(85.0 * i / n), "Копирование файлов…"));
        }
        progress?.Report((92, "Ярлыки и регистрация…"));
        var exe = Path.Combine(dir, "ZapretKVN.exe");
        Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Zapret KVN.lnk"), exe, dir);
        if (desktop) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Zapret KVN.lnk"), exe, dir);
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "Zapret KVN"); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "Zapret"); k.SetValue("InstallLocation", dir);
            k.SetValue("DisplayIcon", exe); k.SetValue("UninstallString", $"\"{exe}\" --uninstall"); k.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --silent");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / 1024), RegistryValueKind.DWord);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) { if (autostart) k.SetValue("ZapretKVN", $"\"{exe}\""); else k.DeleteValue("ZapretKVN", false); }
        progress?.Report((100, "Готово"));
    }

    static void Shortcut(string lnk, string target, string workDir)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell недоступен");
        dynamic sh = Activator.CreateInstance(t)!; dynamic s = sh.CreateShortcut(lnk);
        s.TargetPath = target; s.WorkingDirectory = workDir; s.IconLocation = target + ",0"; s.Description = "Zapret KVN"; s.Save();
    }
}
