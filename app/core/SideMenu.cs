namespace Kvn.Core;

/// What the side menu shows (owner 2026-11-29 and 2026-12-22: every page has its own line in the menu). The window only draws what these rules say.
/// A line is named by its path: `servers` is a section, `servers/subs` a page inside it.
public static class SideMenu
{
    /// Lines of pages inside a section are seen while the menu is unfolded and their section is the open one. One section is open at a time: with several open the last lines of the menu went below the edge of the window.
    public static bool Shown(string path, string openSection, bool unfolded)
    {
        int cut = path.IndexOf('/'); return cut < 0 || unfolded && path[..cut] == openSection;
    }
    /// The line that carries the mark: the page itself, or its section when the page's own line cannot be seen (the menu is folded to icons).
    public static string Marked(string section, string? page, bool unfolded) => page is { Length: > 0 } && unfolded ? section + "/" + page : section;
    /// Entering a section opens it; a page without sub-pages leaves the open one as it is, so nothing moves under the pointer.
    public static string OpenSection(string open, string entered, bool hasPages) => hasPages ? entered : open;
}
