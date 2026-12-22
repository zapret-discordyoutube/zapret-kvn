namespace Kvn.Core;

/// A rectangle on the desktop in physical pixels.
public readonly record struct DesktopRect(int X, int Y, int W, int H) { public int Right => X + W; public int Bottom => Y + H; }

/// Where the window opens again: the place and size it was left at, kept only where the person can still reach its title bar (a monitor that is gone, or a resolution that shrank, must not hide the window off screen).
public static class WindowPlacement
{
    public const double NavMin = 170, NavMax = 420, NavDefault = 212, NavOldDefault = 248;
    public const int MinW = 760, MinH = 520, TitleStrip = 40, Reach = 120;

    /// The rectangle to open at, or null when nothing was saved. `workAreas` are the usable areas of the monitors (the taskbar excluded), the first is the main one.
    public static DesktopRect? Fit(DesktopRect saved, IReadOnlyList<DesktopRect> workAreas)
    {
        if (saved.W <= 0 || saved.H <= 0 || workAreas.Count == 0) return null;
        int w = Math.Max(saved.W, MinW), h = Math.Max(saved.H, MinH);
        foreach (var area in workAreas)
        {   // the title bar strip must show at least `Reach` pixels inside one monitor
            int overlapX = Math.Min(saved.X + w, area.Right) - Math.Max(saved.X, area.X);
            bool titleInside = saved.Y >= area.Y - 8 && saved.Y + TitleStrip <= area.Bottom;
            if (overlapX >= Reach && titleInside)
            {
                int fw = Math.Min(w, area.W), fh = Math.Min(h, area.H);
                int x = Math.Clamp(saved.X, area.X, Math.Max(area.X, area.Right - fw)), y = Math.Clamp(saved.Y, area.Y, Math.Max(area.Y, area.Bottom - fh));
                return new DesktopRect(x, y, fw, fh);
            }
        }
        var main = workAreas[0]; int cw = Math.Min(w, main.W), ch = Math.Min(h, main.H);   // not reachable anywhere: the same size, centred on the main monitor
        return new DesktopRect(main.X + (main.W - cw) / 2, main.Y + (main.H - ch) / 2, cw, ch);
    }
}
