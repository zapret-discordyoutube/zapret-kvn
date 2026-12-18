using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace Kvn.Core;

/// Starts a program as the person, not as the administrator this app runs as (`requireAdministrator`): a ChatGPT, Codex or Claude started from the page «Сервисы» must not inherit administrator rights, and a
/// terminal for Codex CLI or Claude Code even less so (an agent with administrator rights could change the whole system). The token is the shell's (Explorer runs as the person), the environment is the person's
/// own with the given variables on top. Without a shell (no Explorer) the program is not started: the caller says so.
public static class UnelevatedLauncher
{
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonation, int type, out IntPtr newToken);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool DestroyEnvironmentBlock(IntPtr env);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo { public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string? application, StringBuilder commandLine, uint creationFlags, IntPtr environment, string? currentDirectory, ref StartupInfo startup, out ProcessInformation info);

    const uint ProcessQueryLimited = 0x1000, TokenDuplicate = 0x0002, TokenQuery = 0x0008, TokenAll = 0xF01FF, UnicodeEnvironment = 0x400, NewConsole = 0x10;

    /// The environment block: the person's variables (`CreateEnvironmentBlock` of their token) with `extra` on top, sorted as Windows wants it.
    static string Block(IntPtr token, IReadOnlyDictionary<string, string> extra)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (CreateEnvironmentBlock(out var env, token, false))
            try
            {
                var p = env;
                while (true) { var s = Marshal.PtrToStringUni(p); if (string.IsNullOrEmpty(s)) break; int eq = s.IndexOf('=', 1); if (eq > 0) vars[s[..eq]] = s[(eq + 1)..]; p += (s.Length + 1) * 2; }
            }
            finally { DestroyEnvironmentBlock(env); }
        foreach (var (k, v) in extra) vars[k] = v;
        var sb = new StringBuilder(); foreach (var (k, v) in vars) sb.Append(k).Append('=').Append(v).Append('\0'); sb.Append('\0'); return sb.ToString();
    }

    /// Starts `exe` with `arguments` as the person; returns the process id. Throws `Win32Exception` when Windows refuses (no shell, a Store app that cannot be started from its file).
    public static int Start(string exe, string arguments, IReadOnlyDictionary<string, string> extra, bool newConsole = false)
    {
        var shell = GetShellWindow(); if (shell == IntPtr.Zero) throw new Win32Exception(1157, "нет оболочки Windows (Проводника), от имени которой можно запустить программу");
        GetWindowThreadProcessId(shell, out var pid);
        IntPtr process = OpenProcess(ProcessQueryLimited, false, pid), token = IntPtr.Zero, primary = IntPtr.Zero, block = IntPtr.Zero;
        try
        {
            if (process == IntPtr.Zero || !OpenProcessToken(process, TokenDuplicate | TokenQuery, out token) || !DuplicateTokenEx(token, TokenAll, IntPtr.Zero, 2, 1, out primary)) throw new Win32Exception(Marshal.GetLastWin32Error());
            block = Marshal.StringToHGlobalUni(Block(primary, extra));
            var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
            var line = new StringBuilder($"\"{exe}\"" + (arguments.Length > 0 ? " " + arguments : ""));
            if (!CreateProcessWithTokenW(primary, 0, exe, line, UnicodeEnvironment | (newConsole ? NewConsole : 0), block, Path.GetDirectoryName(exe), ref startup, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(info.hThread); CloseHandle(info.hProcess); return info.dwProcessId;
        }
        finally
        {
            if (block != IntPtr.Zero) Marshal.FreeHGlobal(block);
            if (primary != IntPtr.Zero) CloseHandle(primary); if (token != IntPtr.Zero) CloseHandle(token); if (process != IntPtr.Zero) CloseHandle(process);
        }
    }

    /// The paths of the running processes with these names that this app may read (an elevated app reads them all; a protected process is skipped).
    public static List<(int Pid, string Path)> Running(IEnumerable<string> processNames)
    {
        var found = new List<(int, string)>();
        foreach (var name in processNames.Select(n => Path.GetFileNameWithoutExtension(n)).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var p in Process.GetProcessesByName(name))
                using (p) { try { if (p.MainModule?.FileName is { Length: > 0 } f) found.Add((p.Id, f)); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } }
        return found;
    }
}
