#if !WPF
using System.Globalization;
using Kvn.Core;
using Kvn.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
namespace Kvn.Ui.Controls;

/// Colours, inks and the hover card shared by the traffic charts (user request 2026-12-13: «beautiful interactive charts, where the most is, where
/// the peaks are»). Categorical slots 1-3 of the validated reference palette (dataviz skill; all-pairs CVD ΔE ≥ 12.6 light / 12.8 dark), stepped
/// per theme; the light steps sit under 3:1 on white, so every chart also carries a legend, direct labels on the peak and a table on its page.
static class ChartKit
{
    public static readonly string[] RouteNames = { "через VPN", "напрямую", "смешанный" };
    public static Color Series(int slot, bool dark) => (slot, dark) switch
    {
        (0, false) => C(0x25, 0x7d, 0xe0), (0, true) => C(0x33, 0x8c, 0xed),
        (1, false) => C(0xf4, 0x72, 0x30), (1, true) => C(0xe7, 0x66, 0x24),
        (_, false) => C(0x00, 0xb8, 0x94), (_, true) => C(0x00, 0xa8, 0x88),
    };
    /// The sequential blue ramp 100..700 of the reference palette, light to dark: «near zero» to «the most».
    static readonly Color[] Ramp = { C(0xcc, 0xe3, 0xfd), C(0x9d, 0xc8, 0xf7), C(0x6a, 0xab, 0xf1), C(0x33, 0x8c, 0xed), C(0x23, 0x70, 0xcd), C(0x17, 0x57, 0xac), C(0x0e, 0x3d, 0x7e) };
    /// Light theme: pale (little) to deep blue (most); dark theme: the same ramp reversed, deep (little) to bright (most), so «more» always stands out from the surface.
    public static Color Seq(double share, bool dark)
    {
        int i = (int)Math.Round(Math.Clamp(share, 0, 1) * (Ramp.Length - 1));
        return dark ? Ramp[Ramp.Length - 1 - i] : Ramp[i];
    }
    public static Color Ink(bool dark) => dark ? C(0xef, 0xef, 0xef) : C(0x19, 0x19, 0x19);
    public static Color Muted(bool dark) => dark ? C(0x9c, 0x9c, 0x9c) : C(0x66, 0x66, 0x66);
    public static Color GridLine(bool dark) => dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0);
    public static Color Card(bool dark) => dark ? C(0x2c, 0x2c, 0x2c) : C(0xff, 0xff, 0xff);
    public static Color Empty(bool dark) => dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
    static Color C(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);
    public static SolidColorBrush B(Color c) => new(c);
    public static string Bytes(long b) => ProgramsVM.FormatBytes(b);

    public static TextBlock Text(string text, Color color, double size = 11, bool bold = false) => new() { Text = text, FontSize = size, Foreground = B(color), FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };

    /// A legend row: a rounded swatch and the name in the text ink (identity is never colour alone).
    public static StackPanel Legend(bool dark, IEnumerable<(string Name, Color Color)> items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var (name, color) in items)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            item.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = B(color), VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(Text(name, Ink(dark), 12)); row.Children.Add(item);
        }
        return row;
    }

    /// The hover card: a title and lines «swatch name value». Placed beside the pointer, kept inside the chart.
    public static Border Tip(bool dark, string title, IEnumerable<(string Name, string Value, Color? Swatch)> lines)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(Text(title, Ink(dark), 12, bold: true));
        foreach (var (name, value, swatch) in lines)
        {
            var g = new Grid { ColumnSpacing = 8 }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (swatch is { } sw) g.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = B(sw), VerticalAlignment = VerticalAlignment.Center });
            var n = Text(name, Muted(dark), 12); Grid.SetColumn(n, 1); g.Children.Add(n);
            var v = Text(value, Ink(dark), 12, bold: true); Grid.SetColumn(v, 2); g.Children.Add(v);
            panel.Children.Add(g);
        }
        return new Border { Child = panel, Background = B(Card(dark)), BorderBrush = B(GridLine(dark)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 12, 8), MinWidth = 150, IsHitTestVisible = false };
    }

    public static void Place(Canvas canvas, Border tip, Point at, double width, double height)
    {
        tip.Measure(new Size(400, 400)); var w = tip.DesiredSize.Width; var h = tip.DesiredSize.Height;
        double x = at.X + 14; if (x + w > width) x = at.X - w - 14; if (x < 0) x = 0;
        double y = at.Y - h / 2; y = Math.Clamp(y, 0, Math.Max(0, height - h));
        Canvas.SetLeft(tip, x); Canvas.SetTop(tip, y); canvas.Children.Add(tip);
    }

    /// «12 МБ», «1,2 ГБ» on a grid line: the top of the scale rounded up to a readable step.
    public static long NiceTop(long max)
    {
        if (max <= 0) return 1; double p = Math.Pow(1024, Math.Floor(Math.Log(max, 1024))); double v = max / p;
        double[] steps = { 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000 }; foreach (var s in steps) if (v <= s) return (long)(s * p);
        return max;
    }
}

/// «Трафик по дням»: a bar per day, stacked by route (VPN / напрямую / смешанный) with a 2 px gap between segments, rounded tops, a recessive
/// three-line grid, the peak day labelled, and a hover card with the day's split. Days without traffic keep their place.
public sealed class DayBarsChart : UserControl
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(nameof(Bars), typeof(object), typeof(DayBarsChart), new PropertyMetadata(null, (d, _) => ((DayBarsChart)d).Redraw()));
    public object? Bars { get => GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    public double ChartHeight { get; set; } = 220;
    readonly Canvas _c = new(); readonly StackPanel _root = new() { Spacing = 10 }; readonly ContentControl _legend = new();
    int _hover = -1; Point _at;
    public DayBarsChart()
    {
        _root.Children.Add(_legend); _root.Children.Add(_c); Content = _root;
        SizeChanged += (_, _) => Redraw(); ActualThemeChanged += (_, _) => Redraw();
        _c.PointerMoved += (_, e) => { _at = e.GetCurrentPoint(_c).Position; var i = IndexAt(_at.X); if (i != _hover || i >= 0) { _hover = i; Redraw(); } };
        _c.PointerExited += (_, _) => { _hover = -1; Redraw(); };
        _c.Background = new SolidColorBrush(Colors.Transparent);
    }
    bool Dark => ActualTheme == ElementTheme.Dark;
    const double Left = 56, Right = 8, Top = 22, BottomPad = 22;
    int IndexAt(double x) { if (Bars is not IReadOnlyList<DayBar> bars || bars.Count == 0) return -1; double w = ActualWidth - Left - Right; int i = (int)Math.Floor((x - Left) / (w / bars.Count)); return i >= 0 && i < bars.Count ? i : -1; }
    void Redraw()
    {
        _c.Children.Clear(); bool dark = Dark; double width = ActualWidth, h = ChartHeight; _c.Height = h; _c.Width = Math.Max(0, width);
        _legend.Content = ChartKit.Legend(dark, Enumerable.Range(0, 3).Select(i => (ChartKit.RouteNames[i], ChartKit.Series(i, dark))));
        if (width < 120 || Bars is not IReadOnlyList<DayBar> bars || bars.Count == 0) return;
        long top = ChartKit.NiceTop(bars.Max(b => b.Total)); double plotW = width - Left - Right, bottom = h - BottomPad, slot = plotW / bars.Count, bw = Math.Max(2, Math.Min(28, slot * 0.68));
        for (int g = 0; g <= 2; g++)
        {
            double y = Top + (bottom - Top) * g / 2; _c.Children.Add(new Line { X1 = Left, X2 = width - Right, Y1 = y, Y2 = y, Stroke = ChartKit.B(ChartKit.GridLine(dark)), StrokeThickness = 1 });
            var t = ChartKit.Text(ChartKit.Bytes(top - top * g / 2), ChartKit.Muted(dark), 10); t.Measure(new Size(100, 20)); Canvas.SetLeft(t, Left - 8 - t.DesiredSize.Width); Canvas.SetTop(t, y - 7); _c.Children.Add(t);
        }
        int peak = Enumerable.Range(0, bars.Count).OrderByDescending(i => bars[i].Total).First();
        for (int i = 0; i < bars.Count; i++)
        {
            var b = bars[i]; double x = Left + slot * i + (slot - bw) / 2, y = bottom; long[] parts = { b.Vpn, b.Direct, b.Mixed };
            if (i == _hover) { var band = new Rectangle { Width = slot, Height = bottom - Top + 6, Fill = ChartKit.B(ChartKit.Empty(dark)), RadiusX = 4, RadiusY = 4 }; Canvas.SetLeft(band, Left + slot * i); Canvas.SetTop(band, Top - 6); _c.Children.Add(band); }
            int lastNonZero = Array.FindLastIndex(parts, p => p > 0);
            for (int s = 0; s < 3; s++)
            {
                if (parts[s] <= 0) continue; double hh = Math.Max(1.5, (bottom - Top) * parts[s] / top);
                var r = new Rectangle { Width = bw, Height = Math.Max(1, hh - (s == lastNonZero ? 0 : 2)), Fill = ChartKit.B(ChartKit.Series(s, dark)), RadiusX = s == lastNonZero ? 4 : 0, RadiusY = s == lastNonZero ? 4 : 0 };
                y -= hh; Canvas.SetLeft(r, x); Canvas.SetTop(r, y + (s == lastNonZero ? 0 : 2)); _c.Children.Add(r);
            }
            if (i == peak && b.Total > 0)
            {
                var label = ChartKit.Text("пик " + ChartKit.Bytes(b.Total), ChartKit.Ink(dark), 11, bold: true); label.Measure(new Size(200, 20));
                Canvas.SetLeft(label, Math.Clamp(x + bw / 2 - label.DesiredSize.Width / 2, 0, width - label.DesiredSize.Width)); Canvas.SetTop(label, Math.Max(0, y - 18)); _c.Children.Add(label);
            }
        }
        int every = Math.Max(1, (int)Math.Ceiling(bars.Count / Math.Max(1.0, plotW / 56)));
        for (int i = 0; i < bars.Count; i += every)
        { var t = ChartKit.Text(bars[i].Day.ToString("dd.MM", CultureInfo.InvariantCulture), ChartKit.Muted(dark), 10); t.Measure(new Size(60, 20)); Canvas.SetLeft(t, Left + slot * i + slot / 2 - t.DesiredSize.Width / 2); Canvas.SetTop(t, h - 16); _c.Children.Add(t); }
        if (_hover >= 0 && _hover < bars.Count)
        {
            var b = bars[_hover];
            var tip = ChartKit.Tip(dark, b.Day.ToString("dddd, d MMMM", CultureInfo.GetCultureInfo("ru-RU")), new (string, string, Color?)[]
            {
                (ChartKit.RouteNames[0], ChartKit.Bytes(b.Vpn), ChartKit.Series(0, dark)), (ChartKit.RouteNames[1], ChartKit.Bytes(b.Direct), ChartKit.Series(1, dark)),
                (ChartKit.RouteNames[2], ChartKit.Bytes(b.Mixed), ChartKit.Series(2, dark)), ("всего", ChartKit.Bytes(b.Total), null),
            });
            ChartKit.Place(_c, tip, _at, width, h);
        }
    }
}

/// «Когда больше всего»: weekdays × hours of the day, one sequential blue from «almost nothing» to «the most»; the busiest hour is outlined and
/// named, every cell answers on hover. Empty hours stay a faint cell, never a colour.
public sealed class WeekHeatChart : UserControl
{
    public static readonly DependencyProperty MapProperty = DependencyProperty.Register(nameof(Map), typeof(object), typeof(WeekHeatChart), new PropertyMetadata(null, (d, _) => ((WeekHeatChart)d).Redraw()));
    public object? Map { get => GetValue(MapProperty); set => SetValue(MapProperty, value); }
    static readonly string[] Days = { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" };
    static readonly string[] DayNames = { "понедельник", "вторник", "среда", "четверг", "пятница", "суббота", "воскресенье" };
    readonly Canvas _c = new() { Background = new SolidColorBrush(Colors.Transparent) }; (int D, int H) _hover = (-1, -1); Point _at;
    public WeekHeatChart()
    {
        Content = _c; SizeChanged += (_, _) => Redraw(); ActualThemeChanged += (_, _) => Redraw();
        _c.PointerMoved += (_, e) => { _at = e.GetCurrentPoint(_c).Position; _hover = CellAt(_at); Redraw(); };
        _c.PointerExited += (_, _) => { _hover = (-1, -1); Redraw(); };
    }
    bool Dark => ActualTheme == ElementTheme.Dark;
    const double Left = 30, Top = 4, Gap = 2;
    double CellW => Math.Max(6, (ActualWidth - Left - 4) / 24); double CellH => Math.Clamp(CellW * 0.62, 14, 26);
    (int, int) CellAt(Point p) { int h = (int)Math.Floor((p.X - Left) / CellW), d = (int)Math.Floor((p.Y - Top) / CellH); return h is >= 0 and < 24 && d is >= 0 and < 7 ? (d, h) : (-1, -1); }
    void Redraw()
    {
        _c.Children.Clear(); bool dark = Dark; double width = ActualWidth; if (width < 200 || Map is not HeatMap map) return;
        double cw = CellW, ch = CellH, height = Top + ch * 7 + 44; _c.Height = height; _c.Width = width; long max = map.Max;
        (int D, int H) peak = (-1, -1); long best = 0;
        for (int d = 0; d < 7; d++)
        {
            var label = ChartKit.Text(Days[d], ChartKit.Muted(dark), 10); Canvas.SetLeft(label, 0); Canvas.SetTop(label, Top + ch * d + ch / 2 - 7); _c.Children.Add(label);
            for (int hr = 0; hr < 24; hr++)
            {
                long v = map.Cells[d, hr]; if (v > best) { best = v; peak = (d, hr); }
                // Square-root scale: a few huge downloads would otherwise wash every ordinary evening out to the palest step.
                var fill = v <= 0 || max <= 0 ? ChartKit.Empty(dark) : ChartKit.Seq(0.12 + 0.88 * Math.Sqrt((double)v / max), dark);
                var r = new Rectangle { Width = cw - Gap, Height = ch - Gap, RadiusX = 3, RadiusY = 3, Fill = ChartKit.B(fill) };
                if ((d, hr) == _hover) { r.Stroke = ChartKit.B(ChartKit.Ink(dark)); r.StrokeThickness = 1.5; }
                Canvas.SetLeft(r, Left + cw * hr); Canvas.SetTop(r, Top + ch * d); _c.Children.Add(r);
            }
        }
        if (peak.D >= 0)
        {
            var ring = new Rectangle { Width = cw + 2, Height = ch + 2, RadiusX = 4, RadiusY = 4, Stroke = ChartKit.B(ChartKit.Ink(dark)), StrokeThickness = 2 };
            Canvas.SetLeft(ring, Left + cw * peak.H - 2); Canvas.SetTop(ring, Top + ch * peak.D - 2); _c.Children.Add(ring);
        }
        for (int hr = 0; hr < 24; hr += 3) { var t = ChartKit.Text($"{hr:00}", ChartKit.Muted(dark), 10); Canvas.SetLeft(t, Left + cw * hr); Canvas.SetTop(t, Top + ch * 7 + 2); _c.Children.Add(t); }
        // The scale: «меньше» five steps «больше».
        double ly = Top + ch * 7 + 22; var less = ChartKit.Text("меньше", ChartKit.Muted(dark), 10); Canvas.SetLeft(less, Left); Canvas.SetTop(less, ly); _c.Children.Add(less); less.Measure(new Size(100, 20));
        double lx = Left + less.DesiredSize.Width + 6; for (int i = 0; i < 6; i++) { var sw = new Rectangle { Width = 14, Height = 10, RadiusX = 2, RadiusY = 2, Fill = ChartKit.B(i == 0 ? ChartKit.Empty(dark) : ChartKit.Seq(0.12 + 0.88 * Math.Sqrt(i / 5.0), dark)) }; Canvas.SetLeft(sw, lx + i * 16); Canvas.SetTop(sw, ly + 2); _c.Children.Add(sw); }
        var more = ChartKit.Text("больше", ChartKit.Muted(dark), 10); Canvas.SetLeft(more, lx + 6 * 16 + 4); Canvas.SetTop(more, ly); _c.Children.Add(more);
        if (_hover.D >= 0)
        {
            long v = map.Cells[_hover.D, _hover.H]; double share = map.Sum > 0 ? 100.0 * v / map.Sum : 0;
            var tip = ChartKit.Tip(dark, $"{DayNames[_hover.D]}, {_hover.H:00}:00–{(_hover.H + 1) % 24:00}:00", new (string, string, Color?)[] { ("трафик", ChartKit.Bytes(v), null), ("доля недели", share.ToString(share < 10 ? "0.0" : "0", CultureInfo.GetCultureInfo("ru-RU")) + " %", null) });
            ChartKit.Place(_c, tip, _at, width, height);
        }
    }
}

/// «Программы»: the busiest programs as horizontal bars stacked by route, the name on the left and the total on the right (direct labels), a hover
/// card with the split and the share of the period.
public sealed class ProgramBarsChart : UserControl
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(nameof(Bars), typeof(object), typeof(ProgramBarsChart), new PropertyMetadata(null, (d, _) => ((ProgramBarsChart)d).Redraw()));
    public object? Bars { get => GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    readonly Canvas _c = new() { Background = new SolidColorBrush(Colors.Transparent) }; readonly StackPanel _root = new() { Spacing = 10 }; readonly ContentControl _legend = new(); int _hover = -1; Point _at;
    const double RowH = 30, NameW = 170, ValueW = 84;
    public ProgramBarsChart()
    {
        _root.Children.Add(_legend); _root.Children.Add(_c); Content = _root; SizeChanged += (_, _) => Redraw(); ActualThemeChanged += (_, _) => Redraw();
        _c.PointerMoved += (_, e) => { _at = e.GetCurrentPoint(_c).Position; int i = (int)Math.Floor(_at.Y / RowH); _hover = Bars is IReadOnlyList<ProgramBar> b && i >= 0 && i < b.Count ? i : -1; Redraw(); };
        _c.PointerExited += (_, _) => { _hover = -1; Redraw(); };
    }
    bool Dark => ActualTheme == ElementTheme.Dark;
    void Redraw()
    {
        _c.Children.Clear(); bool dark = Dark; double width = ActualWidth;
        _legend.Content = ChartKit.Legend(dark, Enumerable.Range(0, 3).Select(i => (ChartKit.RouteNames[i], ChartKit.Series(i, dark))));
        if (width < 260 || Bars is not IReadOnlyList<ProgramBar> bars || bars.Count == 0) { _c.Height = 0; return; }
        _c.Height = RowH * bars.Count; _c.Width = width; long max = Math.Max(1, bars.Max(b => b.Total)), sum = Math.Max(1, bars.Sum(b => b.Total)); double plot = width - NameW - ValueW - 16;
        for (int i = 0; i < bars.Count; i++)
        {
            var b = bars[i]; double y = RowH * i;
            if (i == _hover) { var band = new Rectangle { Width = width, Height = RowH, RadiusX = 6, RadiusY = 6, Fill = ChartKit.B(ChartKit.Empty(dark)) }; Canvas.SetTop(band, y); _c.Children.Add(band); }
            var name = ChartKit.Text(b.Exe, ChartKit.Ink(dark), 12); name.MaxWidth = NameW - 12; name.TextTrimming = TextTrimming.CharacterEllipsis; Canvas.SetLeft(name, 6); Canvas.SetTop(name, y + 7); _c.Children.Add(name);
            double x = NameW; long[] parts = { b.Vpn, b.Direct, b.Mixed }; int last = Array.FindLastIndex(parts, p => p > 0);
            for (int s = 0; s < 3; s++)
            {
                if (parts[s] <= 0) continue; double w = Math.Max(2, plot * parts[s] / max);
                var r = new Rectangle { Width = Math.Max(1, w - (s == last ? 0 : 2)), Height = 12, Fill = ChartKit.B(ChartKit.Series(s, dark)), RadiusX = s == last ? 4 : 0, RadiusY = s == last ? 4 : 0 };
                Canvas.SetLeft(r, x); Canvas.SetTop(r, y + 9); _c.Children.Add(r); x += w;
            }
            var value = ChartKit.Text(ChartKit.Bytes(b.Total), ChartKit.Ink(dark), 12, bold: i == 0); value.Measure(new Size(200, 20)); Canvas.SetLeft(value, width - value.DesiredSize.Width - 6); Canvas.SetTop(value, y + 7); _c.Children.Add(value);
        }
        if (_hover >= 0)
        {
            var b = bars[_hover]; double share = 100.0 * b.Total / sum;
            var tip = ChartKit.Tip(dark, b.Exe, new (string, string, Color?)[]
            {
                (ChartKit.RouteNames[0], ChartKit.Bytes(b.Vpn), ChartKit.Series(0, dark)), (ChartKit.RouteNames[1], ChartKit.Bytes(b.Direct), ChartKit.Series(1, dark)),
                (ChartKit.RouteNames[2], ChartKit.Bytes(b.Mixed), ChartKit.Series(2, dark)), ("доля за период", share.ToString(share < 10 ? "0.0" : "0", CultureInfo.GetCultureInfo("ru-RU")) + " %", null),
            });
            ChartKit.Place(_c, tip, _at, width, _c.Height);
        }
    }
}
#endif
