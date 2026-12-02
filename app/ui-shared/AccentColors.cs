#if !WPF
using Windows.UI;
namespace Kvn.Ui;

/// The accent colour of the app and the six shades the Fluent controls derive from it (`SystemAccentColor` and its Light1-3 and Dark1-3 resources). Pure colour maths; the window puts them into the resources.
public static class AccentColors
{
    public static Color Parse(string hex)
    {
        hex = (hex ?? "").Trim().TrimStart('#');
        return hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v) : Color.FromArgb(255, 0x00, 0x78, 0xD4);
    }
    static Color Mix(Color a, Color b, double t) => Color.FromArgb(255, (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    /// Light1-3 lean towards white (15, 30, 45 %), Dark1-3 towards black (15, 30, 45 %): the steps Windows itself uses between the shades.
    public static IReadOnlyDictionary<string, Color> Shades(Color accent)
    {
        var white = Color.FromArgb(255, 255, 255, 255); var black = Color.FromArgb(255, 0, 0, 0);
        return new Dictionary<string, Color>
        {
            ["SystemAccentColor"] = accent, ["SystemAccentColorLight1"] = Mix(accent, white, 0.15), ["SystemAccentColorLight2"] = Mix(accent, white, 0.30), ["SystemAccentColorLight3"] = Mix(accent, white, 0.45),
            ["SystemAccentColorDark1"] = Mix(accent, black, 0.15), ["SystemAccentColorDark2"] = Mix(accent, black, 0.30), ["SystemAccentColorDark3"] = Mix(accent, black, 0.45),
        };
    }
}
#endif
