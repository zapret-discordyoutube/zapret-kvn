using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The unit of the live speed. The readings are the ones of the report that asked for it: everything below 100 kbit/s was «0.0».
public class SpeedFormatTests
{
    [Fact]
    public void Kilobits_show_what_megabits_round_away()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture; System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("0.0", SpeedFormat.Number(0.04, SpeedFormat.Mbit)); Assert.Equal("40", SpeedFormat.Number(0.04, SpeedFormat.Kbit)); Assert.Equal("0.3", SpeedFormat.Number(0.0003, SpeedFormat.Kbit)); Assert.Equal("0", SpeedFormat.Number(0, SpeedFormat.Kbit));
            Assert.Equal("1", SpeedFormat.Number(0.00096, SpeedFormat.Kbit)); Assert.Equal("9850", SpeedFormat.Number(9.85, SpeedFormat.Kbit)); Assert.Equal("943" + (char)0xA0 + "000", SpeedFormat.Number(943, SpeedFormat.Kbit)); Assert.Equal("40 Кбит/с", SpeedFormat.WithUnit(0.04, SpeedFormat.Kbit)); Assert.Equal("12.4 Мбит/с", SpeedFormat.WithUnit(12.4, SpeedFormat.Mbit));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Both_dials_have_the_same_places_and_rise()
    {
        Assert.Equal(SpeedFormat.DialMarks(SpeedFormat.Mbit).Count, SpeedFormat.DialMarks(SpeedFormat.Kbit).Count);
        Assert.Equal(new[] { "0", "10", "100", "1к", "10к", "100к", "500к", "1000к" }, SpeedFormat.DialMarks(SpeedFormat.Kbit).Select(m => SpeedFormat.DialMark(m, SpeedFormat.Kbit)));
        Assert.Equal(new[] { "0", "1", "10", "50", "100", "250", "500", "1000" }, SpeedFormat.DialMarks(SpeedFormat.Mbit).Select(m => SpeedFormat.DialMark(m, SpeedFormat.Mbit)));
    }

    /// The widths are the ones measured on the pictures of the real window (26.12.2026): the unit stands after the number with one gap for all of them.
    [Theory]
    [InlineData("40", 54, 61)] [InlineData("0.0", 54, 76)] [InlineData("943 000", 40, 148)]
    public void The_unit_stands_right_after_the_number(string number, double size, double seen) => Assert.InRange(size * SpeedFormat.WidthInEm(number), seen - 4, seen + 4);

    /// Settings of an older version have neither key: the dial stays and the unit is megabits, as before.
    [Fact]
    public void Old_settings_keep_the_dial_and_megabits()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<Settings>("{\"ThemeIndex\":2}")!; Assert.True(old.SpeedDial); Assert.Equal(SpeedFormat.Mbit, old.SpeedUnitIndex);
        old.SpeedDial = false; old.SpeedUnitIndex = SpeedFormat.Kbit; var again = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(old))!; Assert.False(again.SpeedDial); Assert.Equal(SpeedFormat.Kbit, again.SpeedUnitIndex);
    }
}
