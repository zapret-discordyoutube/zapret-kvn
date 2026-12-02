namespace Kvn.Core;

/// What a left click on the notification-area icon does (owner 2026-12-02: "clicking the tray button hides the window to the tray, clicking it again opens the window"): a window that is on screen goes to the tray, a hidden or minimized one comes back.
/// A pure rule, so it is tested alone; the window only carries it out.
public enum TrayClickAction { Hide, Show, RestoreAndShow }

public static class TrayClick
{
    public static TrayClickAction Decide(bool windowVisible, bool minimized)
        => !windowVisible ? TrayClickAction.Show : minimized ? TrayClickAction.RestoreAndShow : TrayClickAction.Hide;
}
