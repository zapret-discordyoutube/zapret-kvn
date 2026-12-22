using Kvn.Core;
using Xunit;
using Box = Kvn.Core.PopupPlacement.Box;
namespace Kvn.Tests;

/// The menu of the notification-area icon beside the panel of hidden icons (owner 2026-12-22: «отображается под панелью, а не над»). The panel and the menu have the proportions of the owner's picture.
public class PopupPlacementTests
{
    static readonly Box Work = new(0, 0, 1920, 1040);   // the taskbar takes the lower 40 pixels
    const int W = 296, H = 330;

    static Box Menu(int x, int y, Box work, Box? holder) { var (mx, my) = PopupPlacement.Where(x, y, W, H, work, holder); return new Box(mx, my, W, H); }

    [Fact]
    public void The_menu_stands_above_the_panel_of_hidden_icons_and_covers_nothing_of_it()
    {
        var panel = new Box(1560, 940, 210, 92); var icon = (X: 1665, Y: 1005);
        Assert.True(Menu(icon.X, icon.Y, Work, null).Overlaps(panel));   // what 1.0.4 did
        var menu = Menu(icon.X, icon.Y, Work, panel);
        Assert.False(menu.Overlaps(panel)); Assert.True(Work.Holds(menu)); Assert.Equal(panel.Y - PopupPlacement.Gap, menu.Bottom);
        Assert.Equal(icon.X, menu.X + W / 2);   // still centred on the icon
    }

    [Fact]
    public void An_icon_in_the_taskbar_keeps_its_place_above_the_taskbar()
    {
        var bar = new Box(0, 1040, 1920, 40);
        Assert.Equal(Menu(1700, 1060, Work, null), Menu(1700, 1060, Work, bar)); Assert.True(Work.Holds(Menu(1700, 1060, Work, bar)));
    }

    [Fact]
    public void The_taskbar_on_another_side_and_a_low_screen_find_a_free_side()
    {
        // on top: the panel hangs under the taskbar, above it there is no room
        var top = new Box(0, 40, 1920, 1040); var under = new Box(1560, 48, 210, 92); var m = Menu(1665, 100, top, under); Assert.False(m.Overlaps(under)); Assert.True(top.Holds(m)); Assert.Equal(under.Bottom + PopupPlacement.Gap, m.Y);
        // at the left
        var left = new Box(60, 0, 1860, 1080); var side = new Box(68, 900, 210, 92); m = Menu(150, 950, left, side); Assert.False(m.Overlaps(side)); Assert.True(left.Holds(m));
        // a low screen: no room above, the menu goes beside
        var low = new Box(0, 0, 1366, 400); var tall = new Box(1100, 200, 210, 190); m = Menu(1200, 300, low, tall); Assert.False(m.Overlaps(tall)); Assert.True(low.Holds(m));
        // a second screen to the left of the main one
        var second = new Box(-1920, 0, 1920, 1040); var there = new Box(-360, 940, 210, 92); m = Menu(-255, 1005, second, there); Assert.False(m.Overlaps(there)); Assert.True(second.Holds(m));
    }

    [Fact]
    public void Only_a_small_topmost_window_counts_as_the_holder_of_the_icon()
    {
        Assert.True(PopupPlacement.IsHolder(new Box(1560, 940, 210, 92), Work, topmost: true)); Assert.True(PopupPlacement.IsHolder(new Box(0, 1040, 1920, 40), Work, topmost: true));
        Assert.False(PopupPlacement.IsHolder(new Box(1560, 940, 210, 92), Work, topmost: false)); Assert.False(PopupPlacement.IsHolder(new Box(0, 0, 1920, 1080), Work, topmost: true));
    }
}
