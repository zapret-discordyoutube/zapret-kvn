using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
namespace Kvn.Services;

public sealed class AutostartException(string message) : Exception(message);

/// Start with Windows: a Task Scheduler task "at logon of this user, highest rights". Port of `platform/windows/startup.py`.
/// The app asks for administrator rights in its manifest, and a `Run` registry entry with such a requirement is silently skipped by Windows at sign-in
/// (no UAC prompt can be shown then); a scheduled task with the highest rights starts without one, and only an already elevated process can create it,
/// which the app is. The task has its own name, so it never touches the task of the Python app.
public static class Autostart
{
    public const string TaskName = "ZapretKVN Next Autostart";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public sealed record Target(string Executable, string Arguments, string WorkingDirectory);

    /// What to start at sign-in: the app, minimized to the tray.
    /// The program to start at logon. A copy laid out as a package (launcher + `app\\`) starts through the LAUNCHER: it applies a staged update before the app starts and rolls back a build that never confirmed itself; started directly, the app would bypass both.
    /// Any other copy (a development run) starts the exe itself.
    public static Target DefaultTarget(string appDirectory)
    {
        if (Kvn.Swap.AppSwap.RootOf(appDirectory) is { } root) return new(Path.Combine(root, Kvn.Swap.AppSwap.LauncherName), "--tray", root);
        return new(Path.Combine(appDirectory, "ZapretKVN.exe"), "--tray", appDirectory);
    }

    public static string CurrentUser() => WindowsIdentity.GetCurrent().Name;

    public static string BuildTaskXml(Target target, string user)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var doc = new XDocument(new XDeclaration("1.0", "UTF-16", null), new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo", new XElement(ns + "Description", "Запуск Zapret KVN при входе в Windows")),
            new XElement(ns + "Triggers", new XElement(ns + "LogonTrigger", new XElement(ns + "Enabled", "true"), new XElement(ns + "UserId", user))),
            new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"), new XElement(ns + "UserId", user), new XElement(ns + "LogonType", "InteractiveToken"), new XElement(ns + "RunLevel", "HighestAvailable"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"), new XElement(ns + "DisallowStartIfOnBatteries", "false"), new XElement(ns + "StopIfGoingOnBatteries", "false"),
                new XElement(ns + "AllowHardTerminate", "false"), new XElement(ns + "StartWhenAvailable", "true"), new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                new XElement(ns + "AllowStartOnDemand", "true"), new XElement(ns + "Enabled", "true"), new XElement(ns + "Hidden", "false"),
                new XElement(ns + "ExecutionTimeLimit", "PT0S"), new XElement(ns + "Priority", "5")),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"), new XElement(ns + "Exec", new XElement(ns + "Command", target.Executable), new XElement(ns + "Arguments", target.Arguments), new XElement(ns + "WorkingDirectory", target.WorkingDirectory)))));
        return doc.Declaration + Environment.NewLine + doc.Root;
    }

    static (int Code, string Output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = ToolText, StandardErrorEncoding = ToolText };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new AutostartException("schtasks не запустился");
        var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(Timeout)) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new AutostartException("Планировщик заданий не ответил"); }
        return (p.ExitCode, (output.Result + error.Result).Trim());
    }
    /// What schtasks writes in: the OEM code page of WINDOWS. The one of the person's region was asked before: a region without code pages (Kazakh, Hindi, Georgian …) says 1 there, .NET refuses that number, and the start of the app ended in a crash report (1.0.12, intake 2026-12-24).
    static readonly Encoding ToolText = OemText(OperatingSystem.IsWindows() ? (int)GetOEMCP() : 866);
    public static Encoding OemText(int codePage) { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); try { return Encoding.GetEncoding(codePage); } catch (Exception e) when (e is ArgumentException or NotSupportedException) { return Encoding.Latin1; } }   // the marks of the XML are ASCII: an unknown page spoils only the letters of a message
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetOEMCP();

    public static bool IsRegistered() => Schtasks("/Query", "/TN", TaskName).Code == 0;

    public static void Enable(Target target)
    {
        var xml = BuildTaskXml(target, CurrentUser()); var file = Path.Combine(Path.GetTempPath(), "zapretkvn_next_autostart_" + Guid.NewGuid().ToString("N")[..8] + ".xml");
        try
        {
            File.WriteAllBytes(file, new UnicodeEncoding(false, true).GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray());   // schtasks reads a task description only as UTF-16 with a BOM
            var (code, output) = Schtasks("/Create", "/TN", TaskName, "/XML", file, "/F");
            if (code != 0) throw new AutostartException(output.Length > 0 ? output : $"schtasks: код {code}");
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    public static void Disable()
    {
        if (!IsRegistered()) return;
        var (code, output) = Schtasks("/Delete", "/TN", TaskName, "/F");
        if (code != 0) throw new AutostartException(output.Length > 0 ? output : $"schtasks: код {code}");
    }

    /// The person's own choice in the settings: switching on takes the task over, switching off removes it unless it starts another copy.
    public static void Apply(bool enabled, Target target) { if (enabled) Enable(target); else if (!IsAnotherCopy(RegisteredCommand(), target)) Disable(); }

    /// The task starts a program outside this copy's folder, and that program is still there: a portable copy beside an installed one (both are made by the installer since 2026-12-22). A moved or removed copy is not «another» one.
    public static bool IsAnotherCopy(string? command, Target target) =>
        command is { Length: > 0 } && !command.StartsWith(target.WorkingDirectory.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(command);

    /// The task as it is registered: the command it starts (to tell a moved portable folder from a correct task).
    public static string? RegisteredCommand()
    {
        var (code, output) = Schtasks("/Query", "/TN", TaskName, "/XML"); if (code != 0) return null;
        return CommandOf(output);
    }

    /// The text of <Command> in a task description. Read by hand on purpose: the launcher asks this too, and `XDocument.Parse` put the whole XML library into its native exe (1.0.8: 6.5 MB instead of 2.7, twice in the package).
    public static string? CommandOf(string xml)
    {
        const string open = "<Command>"; int i = xml.IndexOf(open, StringComparison.Ordinal); if (i < 0) return null;
        int j = xml.IndexOf("</Command>", i += open.Length, StringComparison.Ordinal); if (j < 0) return null;
        return xml[i..j].Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
    }

    /// At start: bring the task in line with the setting and the current path (a portable folder may have been moved). A task of another living copy is left alone: only the person's choice takes it over. Never throws.
    public static void Repair(bool enabled, Target target, Action<string>? log = null)
    {
        try
        {
            var command = RegisteredCommand(); if (IsAnotherCopy(command, target)) { log?.Invoke("Автозапуск принадлежит другой копии программы: " + command); return; }
            if (!enabled) { if (IsRegistered()) Disable(); return; }
            if (!string.Equals(command, target.Executable, StringComparison.OrdinalIgnoreCase)) Enable(target);
        }
        catch (Exception e) when (e is AutostartException or IOException or System.ComponentModel.Win32Exception) { log?.Invoke("Не удалось сверить автозапуск: " + e.Message); }
    }
}
