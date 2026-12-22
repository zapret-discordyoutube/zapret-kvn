using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The rules of the side menu (owner 2026-11-29 and 2026-12-22: every page has its own line). The names are the real ones of `Nav`; the whole menu is clicked through by the picture run (`ShootMenu`).
public class SideMenuTests
{
    [Theory]
    [InlineData("servers", "servers", true, true)] [InlineData("servers/subs", "servers", true, true)] [InlineData("servers/services", "servers", true, true)]
    [InlineData("routing", "servers", true, true)] [InlineData("routing/bypass", "servers", true, false)] [InlineData("routing/bypass", "routing", true, true)]
    [InlineData("servers", "servers", false, true)] [InlineData("servers/subs", "servers", false, false)] [InlineData("updates", "zapret", true, true)]
    public void Sections_are_always_seen_and_pages_only_in_the_open_section(string line, string open, bool unfolded, bool seen) => Assert.Equal(seen, SideMenu.Shown(line, open, unfolded));

    [Theory]
    [InlineData("servers", "subs", true, "servers/subs")] [InlineData("servers", "subs", false, "servers")] [InlineData("history", null, true, "history")] [InlineData("history", null, false, "history")]
    public void The_mark_is_on_the_page_or_on_its_section_when_the_page_has_no_line(string section, string? page, bool unfolded, string marked) => Assert.Equal(marked, SideMenu.Marked(section, page, unfolded));

    [Theory]
    [InlineData("servers", "routing", true, "routing")] [InlineData("routing", "history", false, "routing")] [InlineData("servers", "servers", true, "servers")]
    public void A_page_without_pages_of_its_own_leaves_the_open_section(string open, string entered, bool hasPages, string expected) => Assert.Equal(expected, SideMenu.OpenSection(open, entered, hasPages));

    /// Whatever page is open, folded or not, the line with the mark is a line that is seen: a mark on a hidden line looks like no mark at all.
    [Fact]
    public void The_marked_line_is_always_seen()
    {
        foreach (var (section, page) in new[] { ("servers", "list"), ("servers", "subs"), ("servers", "services"), ("routing", "rules"), ("routing", "config"), ("zapret", "presets"), ("settings", "about"), ("history", null), ("updates", (string?)null) })
            foreach (var was in new[] { "servers", "routing", "zapret", "settings" }) foreach (var unfolded in new[] { true, false })
                Assert.True(SideMenu.Shown(SideMenu.Marked(section, page, unfolded), SideMenu.OpenSection(was, section, page != null), unfolded), $"{section}/{page} after {was}, unfolded {unfolded}");
    }
}
