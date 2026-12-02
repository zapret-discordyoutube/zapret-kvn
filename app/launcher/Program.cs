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
        if (args.Contains("--do-uninstall")) return DoUninstall(args);
        if (args.Contains("--uninstall")) return StartUninstall(args);
        // A verified update waits in update\stage: the launcher is the only part outside app\, so it swaps the folders before the app starts (and rolls back a build that never confirmed itself). --apply-update: the app has just asked for it and is closing, so wait for it.
        try { ApplyUpdate(AppContext.BaseDirectory.TrimEnd('\\', '/'), args.Contains("--apply-update"), args.Contains("--apply-update") || args.Contains("--tray")); } catch (Exception) { }
        args = args.Where(a => a != "--apply-update").ToArray();
        var app = Path.Combine(AppContext.BaseDirectory, "app", "ZapretKVN.exe");
        if (!File.Exists(app)) { try { Kvn.Swap.AppSwap.Repair(AppContext.BaseDirectory.TrimEnd('\\', '/')); } catch (Exception) { } }   // no program in app\: the previous version comes back at once
        if (!File.Exists(app)) { MessageBoxW(IntPtr.Zero, "Не найдена папка app рядом с ZapretKVN.exe.\nПереустановите программу или распакуйте архив целиком.", Caption, 0x10); return 1; }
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
        var deadline = DateTime.UtcNow.AddSeconds(waitForApp ? 45 : 0);
        while (true)
        {
            var outcome = Kvn.Swap.AppSwap.Resolve(root, loginStart);
            if (outcome != Kvn.Swap.SwapOutcome.StillRunning) { Kvn.Swap.AppSwap.CleanStaleStage(root); return; }   // nothing of the app is loaded yet: a stale stage folder can go
            if (DateTime.UtcNow >= deadline) return;
            Thread.Sleep(500);
        }
    }

    // --- uninstall: run from a temp copy so the install folder (including this exe) can be deleted ---
    static int StartUninstall(string[] args)
    {
        bool silent = args.Contains("--silent"); bool purge = args.Contains("--purge"); var dir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        if (!silent)
        {
            if (MessageBoxW(IntPtr.Zero, "Удалить Zapret KVN с этого компьютера?", Caption, 0x24 /* YESNO + QUESTION */) != 6) return 0;
            purge = MessageBoxW(IntPtr.Zero, "Удалить также настройки и статистику?\n(папка %APPDATA%\\ZapretKVN-next; если оставить, они пригодятся при повторной установке)", Caption, 0x24) == 6;
        }
        var tmp = Path.Combine(Path.GetTempPath(), "zapretkvn-uninstall-" + Environment.ProcessId + ".exe");
        File.Copy(Environment.ProcessPath!, tmp, true);
        Process.Start(new ProcessStartInfo(tmp) { UseShellExecute = false, ArgumentList = { "--do-uninstall", dir, purge ? "1" : "0", silent ? "1" : "0" } });
        return 0;
    }

    static int DoUninstall(string[] args)
    {
        int i = Array.IndexOf(args, "--do-uninstall"); var dir = args[i + 1]; bool purge = args[i + 2] == "1", silent = args[i + 3] == "1";
        try
        {
            foreach (var p in Process.GetProcessesByName("ZapretKVN")) { try { if (p.Id != Environment.ProcessId) { p.Kill(true); p.WaitForExit(5000); } } catch { } }
            Thread.Sleep(600);
            foreach (var lnk in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Zapret KVN.lnk"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Zapret KVN.lnk") }) try { File.Delete(lnk); } catch { }
            try { using var k = Registry.CurrentUser.OpenSubKey(RunKey, true); k?.DeleteValue("ZapretKVN", false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            for (int t = 0; t < 10 && Directory.Exists(dir); t++) { try { Directory.Delete(dir, true); } catch { Thread.Sleep(500); } }
            if (purge) { try { var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZapretKVN-next"); if (Directory.Exists(d)) Directory.Delete(d, true); } catch { } }
            if (!silent) MessageBoxW(IntPtr.Zero, Directory.Exists(dir) ? "Программа удалена, но часть файлов осталась в папке:\n" + dir : "Zapret KVN удалён.", Caption, 0x40);
        }
        catch (Exception e) { if (!silent) MessageBoxW(IntPtr.Zero, "Не удалось удалить программу:\n" + e.Message, Caption, 0x10); return 1; }
        var self = Environment.ProcessPath!;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{self}\"") { CreateNoWindow = true, UseShellExecute = false });
        return 0;
    }
}
