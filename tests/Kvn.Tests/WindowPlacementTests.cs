using System.Text.Json;
using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The window comes back where the person left it, and never off screen (a monitor that is gone, a smaller resolution): the rule is a pure function, the values are common real screens (1920x1080 with a 40 px taskbar, a second 2560x1440 monitor to the right).
public class WindowPlacementTests
{
    static readonly DesktopRect Main = new(0, 0, 1920, 1040), Second = new(1920, 0, 2560, 1400);

    [Fact] public void Nothing_saved_means_the_default_place() => Assert.Null(WindowPlacement.Fit(new DesktopRect(0, 0, 0, 0), new[] { Main }));

    [Fact] public void A_place_inside_a_monitor_is_kept_as_it_was() => Assert.Equal(new DesktopRect(300, 120, 1320, 860), WindowPlacement.Fit(new DesktopRect(300, 120, 1320, 860), new[] { Main }));

    [Fact] public void A_place_on_the_second_monitor_is_kept_while_it_is_there_and_comes_to_the_main_one_when_it_is_gone()
    {
        var onSecond = new DesktopRect(2300, 200, 1320, 860);
        Assert.Equal(onSecond, WindowPlacement.Fit(onSecond, new[] { Main, Second }));
        var back = WindowPlacement.Fit(onSecond, new[] { Main })!.Value;   // the second monitor was unplugged
        Assert.True(back.X >= 0 && back.Right <= Main.Right && back.Y >= 0 && back.Bottom <= Main.Bottom, $"the window must be fully on the main monitor, got {back}");
        Assert.Equal(new DesktopRect((1920 - 1320) / 2, (1040 - 860) / 2, 1320, 860), back);   // centred, same size
    }

    [Fact] public void A_window_bigger_than_a_smaller_screen_is_cut_to_it_and_one_with_its_title_bar_above_the_screen_is_brought_down()
    {
        var small = new DesktopRect(0, 0, 1366, 728);
        var fit = WindowPlacement.Fit(new DesktopRect(100, 50, 1920, 1000), new[] { small })!.Value; Assert.True(fit.W <= 1366 && fit.H <= 728 && fit.Right <= 1366 && fit.Bottom <= 728, fit.ToString());
        var above = WindowPlacement.Fit(new DesktopRect(300, -600, 1320, 860), new[] { Main })!.Value; Assert.True(above.Y >= 0, above.ToString());
    }

    [Fact] public void A_tiny_saved_size_is_raised_to_a_usable_one() { var r = WindowPlacement.Fit(new DesktopRect(10, 10, 100, 100), new[] { Main })!.Value; Assert.True(r.W >= WindowPlacement.MinW && r.H >= WindowPlacement.MinH); }

    /// The values go through the same JSON file the app writes; a settings file from an older build (without them) loads with the defaults: menu open and 248 wide, no window saved.
    [Fact]
    public void The_window_and_menu_settings_survive_the_settings_file_and_an_old_file_gets_defaults()
    {
        var cfg = new Settings { WinX = 40, WinY = 30, WinW = 1400, WinH = 900, WinMaximized = true, NavPaneOpen = false, NavPaneWidth = 300 };
        var back = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(cfg))!;
        Assert.Equal((40, 30, 1400, 900, true, false, 300d), (back.WinX, back.WinY, back.WinW, back.WinH, back.WinMaximized, back.NavPaneOpen, back.NavPaneWidth));
        var old = JsonSerializer.Deserialize<Settings>("{\"ThemeIndex\":1}")!; Assert.Equal((0, true, WindowPlacement.NavDefault), (old.WinW, old.NavPaneOpen, old.NavPaneWidth));
        Assert.Equal(WindowPlacement.NavMax, new Settings { NavPaneWidth = 9999 }.NavPaneWidth); Assert.Equal(WindowPlacement.NavMin, new Settings { NavPaneWidth = 10 }.NavPaneWidth);   // a hand-edited width cannot break the layout
    }
}
