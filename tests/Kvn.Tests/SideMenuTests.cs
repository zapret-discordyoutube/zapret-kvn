using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The measures of the side menu: 22 pages under 5 headings (the numbers of `Nav.Menu`); the picture run (`ShootMenu`) clicks the real one through and checks that no line moves.
public class SideMenuTests
{
    /// 763 is what the window of the first start leaves below its title bar (measured on win10): everything is seen there without scrolling.
    [Theory]
    [InlineData(763, 27)] [InlineData(700, 25)] [InlineData(820, 29)] [InlineData(1000, 32)] [InlineData(500, 25)] [InlineData(0, 25)]
    public void Lines_take_the_height_the_window_has_between_two_limits(double height, double row) => Assert.Equal(row, SideMenu.Fit(height, 22, 5).Row);

    [Fact]
    public void The_whole_menu_fits_whenever_the_lines_are_not_at_the_dense_limit()
    {
        for (int h = 500; h <= 1400; h++) { var (row, head) = SideMenu.Fit(h, 22, 5); Assert.Equal(row, Math.Floor(row)); if (row > SideMenu.MinRow) Assert.True(22 * row + 5 * head + 2 * SideMenu.Edge <= h, $"{h}: {row}/{head}"); }
    }

    /// The spare pixels go above the headings, so a group is set apart from the one before it.
    [Fact]
    public void A_heading_is_never_lower_than_a_line_and_takes_the_spare_height() { Assert.Equal((27d, 31d), SideMenu.Fit(763, 22, 5)); Assert.Equal((32d, 41d), SideMenu.Fit(1200, 22, 5)); Assert.Equal((25d, 25d), SideMenu.Fit(500, 22, 5)); }

    [Theory]
    [InlineData("servers", "subs", "servers/subs")] [InlineData("history", null, "history")] [InlineData("history", "", "history")]
    public void The_mark_stands_on_the_open_page(string section, string? page, string line) => Assert.Equal(line, SideMenu.Marked(section, page));
}
