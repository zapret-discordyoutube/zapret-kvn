using System.Runtime.ExceptionServices;
namespace Kvn.Services;

/// One failed helper is no reason to end the program and the VPN with it (owner 2026-12-30: «чтобы такое вообще не могло случаться», «приложение оба не падало никогда»). .NET ends the process when an exception leaves a thread of ours, a timer or an
/// `async void` outside the window. With the guard that thread is over, everything else goes on, and the failure is told at once. The window has a door of its own (`App.OnError`, `UiQueue`). What nobody can live through still ends the process:
/// a full stack, damaged memory, a failure inside native code. The Android twin is `AppCrashStore`.
public static class BackgroundGuard
{
    static readonly object Gate = new(); static bool _installed; static volatile Action<Exception>? _told;

    /// `told`: hears of every failure that was lived through; null = the guard is off and a failure ends the process as before.
    public static void Tell(Action<Exception>? told)
    {
        lock (Gate) { _told = told; if (_installed || told is null) return; ExceptionHandling.SetUnhandledExceptionHandler(Survived); _installed = true; }   // .NET takes one handler for the life of the process
    }

    static bool Survived(Exception error)
    {
        if (_told is not { } told) return false;
        try { told(error); } catch (Exception) { }
        return true;
    }
}
