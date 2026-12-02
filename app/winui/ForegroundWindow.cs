using System.Runtime.InteropServices;
namespace Spike;

/// Brings a window of THIS process to the front when the request comes from another process (the second start of the shortcut). Windows lets only the foreground process (or one it permits) take the foreground, so a bare `Activate()` after the signal
/// of a second start did nothing the person could see (owner 2026-12-02: «when launching the same shortcut nothing happens»; his journal showed the signal arriving twice). The new process, the one the person just started, has the right and hands it over with
/// `AllowSetForegroundWindow` before it signals; the running copy then restores the window and takes the foreground, with the thread-attach and topmost steps as a fallback when the right did not arrive in time.
static class ForegroundWindow
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint attach, uint to, bool on);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    const int SW_SHOW = 5, SW_RESTORE = 9, ASFW_ANY = -1; const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_SHOWWINDOW = 0x40; static readonly IntPtr TopMost = new(-1), NotTopMost = new(-2);

    /// Called by the NEW process before it signals the running copy: any process may take the foreground now.
    public static void AllowAnyProcess() { try { AllowSetForegroundWindow(ASFW_ANY); } catch (Exception) { } }

    /// Whether the window is the foreground window of the system now.
    public static bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    public static void Bring(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            ShowWindow(hwnd, IsIconic(hwnd) ? SW_RESTORE : SW_SHOW);
            var foreground = GetForegroundWindow(); uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _); uint mine = GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != mine && AttachThreadInput(mine, foregroundThread, true);   // the input queue of the window that has the foreground: its right is shared for a moment
            SetWindowPos(hwnd, TopMost, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW); SetWindowPos(hwnd, NotTopMost, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);   // on top of the others, not pinned there
            BringWindowToTop(hwnd); SetForegroundWindow(hwnd);
            if (attached) AttachThreadInput(mine, foregroundThread, false);
        }
        catch (Exception) { }
    }
}
