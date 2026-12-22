namespace Kvn.Core;

/// Where the popup menu of the notification-area icon stands. Screen pixels, no window calls, so every case has a test.
/// The icon sits either in the taskbar or in the panel of hidden icons (the arrow next to the clock). That panel is a topmost window like the menu itself, and Explorer raises it as it likes: the menu opened «above the cursor» lay half
/// UNDER it (owner 2026-12-22, Windows 10 and 11). So the menu does not fight for the order of windows: it stands beside the panel and covers nothing of it.
public static class PopupPlacement
{
    public readonly record struct Box(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width; public int Bottom => Y + Height;
        public bool Overlaps(Box o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
        public bool Holds(Box o) => o.X >= X && o.Y >= Y && o.Right <= Right && o.Bottom <= Bottom;
    }

    public const int Edge = 8, Gap = 8;

    /// `work` is the screen without the taskbar; `holder` is the window that holds the icon (the panel of hidden icons, or the taskbar), null when it is not known.
    /// Above the holder first, then below, to the left, to the right; the first place that is wholly on the screen wins. With no such place the menu is only kept inside the screen.
    public static (int X, int Y) Where(int cursorX, int cursorY, int width, int height, Box work, Box? holder)
    {
        int X(int x) => Math.Clamp(x, work.X + Edge, Math.Max(work.X + Edge, work.Right - width - Edge));
        int Y(int y) => Math.Clamp(y, work.Y + Edge, Math.Max(work.Y + Edge, work.Bottom - height - Edge));
        int cx = X(cursorX - width / 2), cy = Y(cursorY - height - 10);
        if (holder is not { } h || !new Box(cx, cy, width, height).Overlaps(h)) return (cx, cy);
        foreach (var (x, y) in new[] { (cx, h.Y - Gap - height), (cx, h.Bottom + Gap), (h.X - Gap - width, cy), (h.Right + Gap, cy) })
            if (work.Holds(new Box(x, y, width, height))) return (x, y);
        return (cx, cy);
    }

    /// Whether the window under the icon can be the panel of hidden icons or the taskbar, and not the desktop or a big window the cursor happens to be over (the menu key opens the menu with the cursor anywhere).
    public static bool IsHolder(Box window, Box work, bool topmost) => topmost && window.Width > 0 && window.Height > 0 && (long)window.Width * window.Height * 3 <= (long)work.Width * work.Height;
}
