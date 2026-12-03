using System.Runtime.InteropServices;
namespace Spike;

/// Windows ending the session (shutdown, restart, sign-out) ends the app without its exit path, so the system proxy of "proxy" mode stayed set and nothing opened until the next start of the app
/// (field report 2026-12-03). The main window (shown or hidden in the tray: every top-level window gets these messages) is subclassed: WM_QUERYENDSESSION is answered «yes», and on
/// WM_ENDSESSION with «the session really ends» the action runs at once, synchronously. A shutdown that another program cancels does not touch a working connection.
static class SessionEndHook
{
    const uint WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
    delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr refData);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    static SubclassProc? _proc;   // kept alive for the life of the window: a collected delegate would crash the message loop
    static Action? _onEnd; static int _done;

    public static void Attach(IntPtr hwnd, Action onSessionEnd)
    {
        _onEnd = onSessionEnd; _proc = Proc;
        SetWindowSubclass(hwnd, _proc, (UIntPtr)0x4B564E, UIntPtr.Zero);
    }

    static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (msg == WM_QUERYENDSESSION) return (IntPtr)1;
        if (msg == WM_ENDSESSION && wParam != IntPtr.Zero && Interlocked.Exchange(ref _done, 1) == 0) { try { _onEnd?.Invoke(); } catch { } return IntPtr.Zero; }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
