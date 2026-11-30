using System.Runtime.InteropServices;
namespace Kvn.Services.Updates;

/// What is on the screen: a game, a video or a presentation over the whole screen, now or in the last minutes. One rule with the old app and Zapret 2 GUI (`zapret_update/screen.py`): an update restarts the program and cuts the connection for a few seconds, which in a game is a lost match.
/// The two signs (Windows' answer to `SHQueryUserNotificationState` and the window in front) also go to the statistics server as one short code (`2f`, `5p`): by it the owner can see how far the rule can be trusted.
public static class ScreenState
{
    public const char Full = 'f', Bare = 'b', Part = 'p', Shell = 's', Own = 'o';   // over the whole screen / the same without title and frame (a game or a video) / part of the screen / desktop or taskbar / the program's own window
    const int NotPresent = 1, Busy = 2, RunningD3dFull = 3, PresentationMode = 4, App = 7;
    /// How long «busy» is believed after the game was last seen over the whole screen: minimised the game and went to Discord, the update still waits.
    public static readonly TimeSpan GameMemory = TimeSpan.FromMinutes(10);
    static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    /// A Direct3D full-screen game and presentation mode are plain answers. «Busy» (2) is vague (invisible windows and foreign shells give it too): it counts only if the window in front really covers the screen. Games in «borderless window» mode are plain windows to Windows (5): the window itself gives them away (the whole screen, no title, no frame). Away from the PC (1) nothing stops an update.
    public static bool IsFullscreen(int state, char foreground)
    {
        if (state == NotPresent) return false;
        if (state is RunningD3dFull or PresentationMode || foreground == Bare) return true;
        return state is Busy or App && foreground is Full or Bare;
    }
    public static string Code(int state, char foreground) => state == 0 ? "" : state.ToString() + (foreground == '\0' ? "" : foreground.ToString());

    static readonly object _lock = new(); static DateTime _lastFullscreen = DateTime.MinValue;
    /// A game or video over the whole screen now, or seen there within `GameMemory`. `read` and `now` are for tests (the real answer of Windows is the default).
    public static bool FullscreenActive(Func<(int State, char Foreground)>? read = null, DateTime? now = null)
    {
        var moment = now ?? DateTime.UtcNow; var (state, foreground) = (read ?? Read)();
        if (state == NotPresent) return false;   // locked screen: the person is away, the best time to update
        if (IsFullscreen(state, foreground)) { lock (_lock) _lastFullscreen = moment; return true; }
        lock (_lock) return _lastFullscreen != DateTime.MinValue && moment - _lastFullscreen < GameMemory;
    }
    public static void ForgetMemory() { lock (_lock) _lastFullscreen = DateTime.MinValue; }
    public static string CurrentCode() { var (s, f) = Read(); return Code(s, f); }

    public static (int State, char Foreground) Read() => (NotificationState(), ForegroundKind());

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int index);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }

    static int NotificationState() { try { return SHQueryUserNotificationState(out var s) == 0 ? s : 0; } catch (Exception) { return 0; } }
    static char ForegroundKind()
    {
        try
        {
            var window = GetForegroundWindow(); if (window == IntPtr.Zero) return Shell;
            var name = new System.Text.StringBuilder(64); GetClassName(window, name, 64); if (ShellClasses.Contains(name.ToString())) return Shell;
            GetWindowThreadProcessId(window, out var owner); if (owner == (uint)Environment.ProcessId) return Own;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; var monitor = MonitorFromWindow(window, 2);
            if (!GetWindowRect(window, out var rect) || !GetMonitorInfo(monitor, ref info)) return '\0';
            var screen = info.Monitor; bool covers = rect.Left <= screen.Left && rect.Top <= screen.Top && rect.Right >= screen.Right && rect.Bottom >= screen.Bottom;
            if (!covers) return Part;
            uint style = (uint)GetWindowLong(window, -16); bool captioned = (style & 0x00C00000) == 0x00C00000, sizable = (style & 0x00040000) != 0;   // a plain maximised window has a title; a game or a video does not
            return captioned || sizable ? Full : Bare;
        }
        catch (Exception) { return '\0'; }
    }
}
