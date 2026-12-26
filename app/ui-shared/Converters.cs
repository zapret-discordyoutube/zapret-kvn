#if WPF
using System.Windows; using System.Windows.Data; using System.Windows.Media; using System.Globalization;
#else
using Microsoft.UI; using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Data; using Microsoft.UI.Xaml.Media;
#endif
namespace Kvn.Ui;

static class B
{
#if WPF
    public static SolidColorBrush Rgb(byte r, byte g, byte b) => new(System.Windows.Media.Color.FromRgb(r, g, b));
#else
    public static SolidColorBrush Rgb(byte r, byte g, byte b) => new(Windows.UI.Color.FromArgb(255, r, g, b));
#endif
    public static readonly SolidColorBrush Green = Rgb(46, 194, 126), Amber = Rgb(245, 166, 35), Red = Rgb(232, 76, 61), Grey = Rgb(142, 142, 147), Blue = Rgb(76, 160, 255);
    /// The amber of WORDS: the bright one of the dots is almost invisible as text on the white card (2:1), this one is read in both themes.
    public static readonly SolidColorBrush AmberText = Rgb(214, 126, 0);
}

public abstract class ConverterBase : IValueConverter
{
    public abstract object Conv(object? v, object? p);
#if WPF
    public object Convert(object value, Type t, object parameter, CultureInfo c) => Conv(value, parameter);
    public object ConvertBack(object value, Type t, object parameter, CultureInfo c) => throw new NotSupportedException();
#else
    public object Convert(object value, Type t, object parameter, string l) => Conv(value, parameter);
    public object ConvertBack(object value, Type t, object parameter, string l) => throw new NotSupportedException();
#endif
}
public sealed class VisConverter : ConverterBase
{
    public override object Conv(object? v, object? p) { bool b = v is bool x ? x : v != null; if (p as string == "not") b = !b; return b ? Visibility.Visible : Visibility.Collapsed; }
}
public sealed class StateBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "on" => B.Green, "silent" => B.Red, "connecting" or "stopping" => B.Amber, _ => B.Grey };
}
/// The favourite star: a soft golden gradient (light top, deeper gold below) when it is set, a faint gold outline colour when it is not.
public sealed class StarBrushConverter : ConverterBase
{
#if !WPF
    static readonly Microsoft.UI.Xaml.Media.LinearGradientBrush Gold = new() { StartPoint = new Windows.Foundation.Point(0.5, 0), EndPoint = new Windows.Foundation.Point(0.5, 1), GradientStops = { new() { Color = Windows.UI.Color.FromArgb(255, 255, 226, 120), Offset = 0 }, new() { Color = Windows.UI.Color.FromArgb(255, 245, 176, 24), Offset = 1 } } };
    static readonly SolidColorBrush Faint = new(Windows.UI.Color.FromArgb(150, 232, 176, 60));
    public override object Conv(object? v, object? p) => v is true ? Gold : Faint;
#else
    public override object Conv(object? v, object? p) => v;
#endif
}
public sealed class PingBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "good" => B.Green, "mid" => B.Amber, "bad" => B.Red, _ => B.Grey };
}
/// The background of a server row by its state: a soft green tint for the server the VPN runs through, a soft amber one for the server being connected to (the moment of switching), nothing for the others.
public sealed class RowBrushConverter : ConverterBase
{
#if WPF
    static SolidColorBrush Tint(byte r, byte g, byte b) => new(System.Windows.Media.Color.FromArgb(46, r, g, b));
#else
    static SolidColorBrush Tint(byte r, byte g, byte b) => new(Windows.UI.Color.FromArgb(46, r, g, b));
#endif
    static readonly SolidColorBrush Green = Tint(46, 194, 126), Amber = Tint(245, 166, 35), None = new(Microsoft.UI.Colors.Transparent);
    public override object Conv(object? v, object? p) => (v as string) switch { "current" => Green, "target" => Amber, _ => None };
}
/// The bar at the left edge of a server row (full colour, same states as the tint).
public sealed class RowBarBrushConverter : ConverterBase
{
    static readonly SolidColorBrush None = new(Microsoft.UI.Colors.Transparent);
    public override object Conv(object? v, object? p) => (v as string) switch { "current" => B.Green, "target" => B.Amber, _ => None };
}
/// The left margin of a row by its depth in the group tree.
public sealed class IndentConverter : ConverterBase
{
#if !WPF
    public override object Conv(object? v, object? p) => new Thickness(v is int d ? Math.Max(0, d) * 14 : 0, 0, 0, 0);
#else
    public override object Conv(object? v, object? p) => new System.Windows.Thickness(v is int d ? Math.Max(0, d) * 14 : 0, 0, 0, 0);
#endif
}
/// The background of a mode tile: a tint of the app's accent colour when it is the chosen mode, a quiet grey otherwise.
public sealed class ModeTileBrushConverter : ConverterBase
{
#if !WPF
    public override object Conv(object? v, object? p)
    {
        if ((v as string) == "on" && Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue("SystemAccentColor", out var c) && c is Windows.UI.Color accent) return new SolidColorBrush(Windows.UI.Color.FromArgb(70, accent.R, accent.G, accent.B));
        return new SolidColorBrush(Windows.UI.Color.FromArgb((v as string) == "on" ? (byte)70 : (byte)28, 128, 128, 128));
    }
#else
    public override object Conv(object? v, object? p) => B.Grey;
#endif
}
public sealed class DiagBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "ok" => B.Green, "warn" => B.Amber, "running" => B.Blue, _ => B.Grey };
}
public sealed class LevelBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "ERROR" => B.Red, "WARN" => B.AmberText, "INFO" => B.Blue, _ => B.Grey };
}
public sealed class ToastBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "success" => B.Green, "warning" => B.Amber, "error" => B.Red, _ => B.Blue };
}
public sealed class VerdictBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "pass" => B.Green, "frozen" => B.Red, "inconclusive" => B.Amber, _ => B.Grey };
}
public sealed class RouteBrushConverter : ConverterBase
{
    public override object Conv(object? v, object? p) => (v as string) switch { "Прокси" => B.Blue, "Напрямую" or "Прямой" => B.Grey, _ => B.Red };
}

#if !WPF
public sealed class FlagImageConverter : ConverterBase
{
    static readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> Cache = new();
    public static Microsoft.UI.Xaml.Media.Imaging.BitmapImage? For(string? cc)
    {
        var f = Kvn.Core.Flags.File(cc ?? ""); if (f == null) return null;
        lock (Cache) { if (!Cache.TryGetValue(f, out var img)) { img = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 96, UriSource = new Uri(f) }; Cache[f] = img; } return img; }
    }
    public override object Conv(object? v, object? p) => For(v as string)!;
}

/// PNG bytes made in memory (the QR code of a phone that pairs with this PC) as a picture; null for no bytes. Nothing is written to disk: the code carries the phone's password.
public sealed class PngImageConverter : ConverterBase
{
    public override object Conv(object? v, object? p)
    {
        if (v is not byte[] { Length: > 0 } png) return null!;
        var image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(); image.SetSource(System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(new System.IO.MemoryStream(png))); return image;
    }
}
#endif
