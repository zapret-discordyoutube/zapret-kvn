// ZapretKVN.exe in the package root. Starts app\ZapretKVN.exe (the real program) and exits; the install folder then holds
// one clean exe instead of hundreds of loose files. Also the uninstaller: "ZapretKVN.exe --uninstall [--silent] [--purge]".
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);
    const string Caption = "Zapret KVN", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN", RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    static int Main(string[] args)
    {
        // started by a link: the text of the link is not to be trusted, so of the whole command line only a clean link stays, and no other switch is looked at
        if (Kvn.Swap.LinkSchemes.Arguments(args) is { } byLink) args = byLink;
        if (args.Contains("--do-uninstall")) return DoUninstall(args);
        if (args.Contains("--uninstall")) return StartUninstall(args);
        // A verified update waits in update\files with its plan: the launcher is the only part outside app\, so it puts the new files in place before the app starts (and puts the old ones back for a build that never confirmed itself). --apply-update: the app has just asked for it and is closing, so wait for it.
        try { ApplyUpdate(AppContext.BaseDirectory.TrimEnd('\\', '/'), args.Contains("--apply-update"), args.Contains("--apply-update") || args.Contains("--tray")); } catch (Exception) { }
        args = args.Where(a => a != "--apply-update").ToArray();
        var app = Path.Combine(AppContext.BaseDirectory, "app", "ZapretKVN.exe");
        if (!File.Exists(app)) { try { Kvn.Swap.AppSwap.Repair(AppContext.BaseDirectory.TrimEnd('\\', '/')); } catch (Exception) { } }   // no program in app\: the previous version comes back at once
        if (!File.Exists(app)) { MessageBoxW(IntPtr.Zero, "Не найдена папка app рядом с ZapretKVN.exe.\nЗапустите установщик ещё раз и выберите эту папку.", Caption, 0x10); return 1; }
        try
        {
            // The app asks for administrator rights (TUN needs them): ShellExecute shows the one UAC prompt, a plain CreateProcess would fail with error 740.
            var psi = new ProcessStartInfo(app) { WorkingDirectory = Path.GetDirectoryName(app)!, UseShellExecute = true, Verb = "runas", Arguments = string.Join(' ', args.Select(a => a.Contains(' ') ? '"' + a + '"' : a)) };
            Process.Start(psi); return 0;
        }
        catch (Exception e) { MessageBoxW(IntPtr.Zero, "Не удалось запустить программу:\n" + e.Message, Caption, 0x10); return 1; }
    }

    static void ApplyUpdate(string root, bool waitForApp, bool loginStart)
    {
        var deadline = DateTime.UtcNow.AddSeconds(waitForApp ? 45 : 0); var clock = Stopwatch.StartNew(); string held = "", holders = "";
        void Note() { if (held.Length > 0 && clock.ElapsedMilliseconds >= 3000) Kvn.Swap.AppSwap.NoteWait(root, clock.ElapsedMilliseconds, held, holders); }   // an app that closes in its usual second is not worth a line
        while (true)
        {
            var outcome = Kvn.Swap.AppSwap.Resolve(root, loginStart);
            if (outcome != Kvn.Swap.SwapOutcome.StillRunning) { Note(); Kvn.Swap.AppSwap.CleanLeftovers(root); try { Kvn.Swap.AppSwap.EnsureLedger(root); } catch (Exception) { } return; }   // nothing of the app is loaded yet: leftovers can go, file by file
            held = Kvn.Swap.AppSwap.Held; if (held.Length > 0 && clock.ElapsedMilliseconds >= 2000 && Kvn.Swap.FileHolders.Of(held) is { Length: > 0 } now) holders = now;
            if (DateTime.UtcNow >= deadline) { Note(); return; }
            Thread.Sleep(500);
        }
    }

    // --- uninstall: run from a temp copy so the launcher at the root can be deleted too. Only files the program put there go (the ledger install-files.txt), file by file; the folder goes only if nothing else is left in it
    // (0.9.x deleted the whole install folder: a copy unpacked straight into Downloads would have taken the whole Downloads folder with it). ---
    static int StartUninstall(string[] args)
    {
        bool silent = args.Contains("--silent"); bool purge = args.Contains("--purge"); var dir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        if (!silent)
        {
            if (MessageBoxW(IntPtr.Zero, "Удалить Zapret KVN с этого компьютера?", Caption, 0x24 /* YESNO + QUESTION */) != 6) return 0;
            purge = MessageBoxW(IntPtr.Zero, "Удалить также настройки и статистику?\n(папка " + (IsPortable(dir) ? "data рядом с программой" : "%APPDATA%\\ZapretKVN-next") + "; если оставить, они пригодятся при повторной установке)", Caption, 0x24) == 6;
        }
        var tmp = Path.Combine(Path.GetTempPath(), "zapretkvn-uninstall-" + Environment.ProcessId + ".exe");
        File.Copy(Environment.ProcessPath!, tmp, true);
        Process.Start(new ProcessStartInfo(tmp) { UseShellExecute = false, ArgumentList = { "--do-uninstall", dir, purge ? "1" : "0", silent ? "1" : "0" } });
        return 0;
    }

    static bool IsPortable(string dir)
    {
        string? At(RegistryKey hive) { try { using var k = hive.OpenSubKey(UninstallKey); return (k?.GetValue("InstallLocation") as string)?.Trim() is { Length: > 3 } d ? d : null; } catch (Exception) { return null; } }
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return Kvn.Swap.SetupFolder.Look(dir, At(hklm), At(Registry.CurrentUser)) == Kvn.Swap.SetupFolder.Holds.PortableCopy;
    }

    static int DoUninstall(string[] args)
    {
        int i = Array.IndexOf(args, "--do-uninstall"); var dir = args[i + 1]; bool purge = args[i + 2] == "1", silent = args[i + 3] == "1";
        try
        {
            foreach (var p in Process.GetProcessesByName("ZapretKVN")) { try { if (p.Id == Environment.ProcessId) continue; var path = p.MainModule?.FileName; if (path is null || path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) { p.Kill(true); p.WaitForExit(5000); } } catch { } }
            Thread.Sleep(600);
            // a portable copy beside an installed one: the shortcuts, the entry in «Приложения» and the settings in %APPDATA% are the installed copy's
            bool portable = IsPortable(dir);
            if (!portable) foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.CommonDesktopDirectory })
                try { var lnk = Path.Combine(Environment.GetFolderPath(folder), "Zapret KVN.lnk"); if (File.Exists(lnk)) File.Delete(lnk); } catch { }
            try { if (!portable || Kvn.Services.Autostart.RegisteredCommand()?.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) == true) Kvn.Services.Autostart.Disable(); } catch { }   // the app's own sign-in task
            if (!portable) try { Kvn.Swap.LinkSchemes.Unregister(dir); } catch { }
            if (!portable)
            {
            try { using var k = Registry.CurrentUser.OpenSubKey(RunKey, true); k?.DeleteValue("ZapretKVN", false); } catch { }   // the Run entry of the 0.9.x installer
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); hklm.DeleteSubKeyTree(UninstallKey, false); } catch { }
            }
            var ledger = Kvn.Swap.OwnFiles.ReadLedger(dir).ToList();
            if (ledger.Count == 0)   // a copy without a ledger: the launcher and the files of app\ are the program's by construction, nothing else is touched
            {
                ledger.AddRange(Kvn.Swap.AppSwap.KnownRootFiles);
                var app = Kvn.Swap.AppSwap.AppPath(dir); if (Directory.Exists(app)) ledger.AddRange(Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)));
            }
            for (int t = 0; t < 10; t++) { if (Kvn.Swap.OwnFiles.DeleteFiles(dir, ledger).Count == 0) break; Thread.Sleep(500); }
            foreach (var own in new[] { Kvn.Swap.AppSwap.UpdateDir, Kvn.Swap.AppSwap.Prev, Kvn.Swap.AppSwap.Bad }) Kvn.Swap.OwnFiles.DeleteTree(Path.Combine(dir, own), dir);
            Kvn.Swap.OwnFiles.DeleteFiles(dir, new[] { Kvn.Swap.AppSwap.LauncherName + ".old", Kvn.Swap.AppSwap.LauncherName + ".new" });
            if (purge)
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); if (!portable) Kvn.Swap.OwnFiles.DeleteTree(Path.Combine(appData, "ZapretKVN-next"), appData);
                Kvn.Swap.OwnFiles.DeleteTree(Path.Combine(dir, "data"), dir);   // a portable copy keeps its settings beside it
                Kvn.Swap.OwnFiles.DeleteTree(Kvn.Swap.AppSwap.AppPath(dir), dir);   // and what the person made inside the program's folder (their own Zapret presets)
            }
            Kvn.Swap.OwnFiles.TryRemoveEmptyDir(Kvn.Swap.AppSwap.AppPath(dir)); Kvn.Swap.OwnFiles.TryRemoveEmptyDir(dir);
            if (!silent) MessageBoxW(IntPtr.Zero, Directory.Exists(dir) ? "Zapret KVN удалён. Папка осталась, потому что в ней есть файлы, которые ставила не программа:\n" + dir : "Zapret KVN удалён.", Caption, 0x40);
        }
        catch (Exception e) { if (!silent) MessageBoxW(IntPtr.Zero, "Не удалось удалить программу:\n" + e.Message, Caption, 0x10); return 1; }
        var self = Environment.ProcessPath!;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{self}\"") { CreateNoWindow = true, UseShellExecute = false });
        return 0;
    }
}
