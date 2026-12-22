namespace Kvn.Core;

/// The measures of the side menu (owner 2026-11-29: every page is one click away; 2026-12-22 on 1.0.3: «чтобы все пункты открыты были, а то туда-сюда прыгает», «компактнее, но красивее»).
/// Every page has a line of its own that is always there, so opening a page moves nothing. All lines fit into the window of the usual size: the lines take the height the window has, between a dense and an airy limit; below that the menu scrolls.
public static class SideMenu
{
    public const double MinRow = 25, MaxRow = 32, HeadMost = 1.3, Edge = 6;
    /// The height of a line and of a group heading for a menu of this height. Whole pixels: text on half a pixel is blurred.
    public static (double Row, double Head) Fit(double height, int lines, int heads)
    {
        double room = height - 2 * Edge, row = Math.Clamp(Math.Floor(room / (lines + heads)), MinRow, MaxRow);
        return (row, Math.Clamp(Math.Floor((room - lines * row) / Math.Max(1, heads)), row, Math.Floor(row * HeadMost)));   // what is left goes above the headings: it sets the groups apart
    }
    /// The page the mark stands on: the page inside the section, or the section itself when it has no pages.
    public static string Marked(string section, string? page) => page is { Length: > 0 } ? section + "/" + page : section;
}
