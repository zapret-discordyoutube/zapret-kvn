#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
namespace Kvn.Ui.Controls;

/// A small chart of a series of measurements: a line with a dot at every point (`Mode` = `line`) or bars (`bars`); a check that got no answer is a red mark on the baseline. The axis shows the smallest and the largest value and the times of the first and the last point.
public sealed class HistoryChart : UserControl
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series), typeof(object), typeof(HistoryChart), new PropertyMetadata(null, (d, _) => ((HistoryChart)d).Redraw()));
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(string), typeof(HistoryChart), new PropertyMetadata("line", (d, _) => ((HistoryChart)d).Redraw()));
    public object? Series { get => GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    readonly Canvas _c = new() { Height = 120 };
    public HistoryChart() { Content = _c; Height = 120; SizeChanged += (_, _) => Redraw(); ActualThemeChanged += (_, _) => Redraw(); }
    bool Dark => ActualTheme == ElementTheme.Dark;
    void Redraw()
    {
        _c.Children.Clear(); double w = ActualWidth, h = 120; if (w < 60 || Series is not IReadOnlyList<ChartPoint> pts || pts.Count == 0) return;
        var ink = Dark ? Color.FromArgb(255, 236, 231, 221) : Color.FromArgb(255, 40, 40, 40); var grid = Color.FromArgb(50, ink.R, ink.G, ink.B); var blue = Dark ? Color.FromArgb(255, 110, 126, 255) : Color.FromArgb(255, 50, 70, 220); var red = Color.FromArgb(255, 232, 76, 61);
        double left = 44, right = w - 8, top = 8, bottom = h - 22; var ok = pts.Where(p => p.Ok).Select(p => p.Value).ToList(); double hi = ok.Count > 0 ? Math.Max(ok.Max(), 1e-9) : 1, lo = 0; hi *= 1.08;
        for (int i = 0; i <= 2; i++) { double y = top + (bottom - top) * i / 2; _c.Children.Add(new Line { X1 = left, X2 = right, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(grid), StrokeThickness = 1 }); var t = new TextBlock { Text = (hi - (hi - lo) * i / 2).ToString(hi >= 100 ? "0" : "0.#"), FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(170, ink.R, ink.G, ink.B)) }; Canvas.SetLeft(t, 2); Canvas.SetTop(t, y - 7); _c.Children.Add(t); }
        double X(int i) => pts.Count == 1 ? (left + right) / 2 : left + (right - left) * i / (pts.Count - 1); double Y(double v) => bottom - (bottom - top) * Math.Clamp((v - lo) / (hi - lo), 0, 1);
        if (Mode == "bars")
        {
            double bw = Math.Max(2, Math.Min(18, (right - left) / pts.Count - 2));
            for (int i = 0; i < pts.Count; i++) { var r = new Rectangle { Width = bw, Height = Math.Max(2, bottom - Y(pts[i].Value)), Fill = new SolidColorBrush(pts[i].Ok ? blue : red) }; Canvas.SetLeft(r, X(i) - bw / 2); Canvas.SetTop(r, Y(pts[i].Value)); _c.Children.Add(r); }
        }
        else
        {
            var line = new Polyline { Stroke = new SolidColorBrush(blue), StrokeThickness = 1.6 }; var run = new List<Point>();
            for (int i = 0; i < pts.Count; i++)
            {
                if (!pts[i].Ok) { var m = new Rectangle { Width = 6, Height = 6, Fill = new SolidColorBrush(red), RadiusX = 1, RadiusY = 1 }; Canvas.SetLeft(m, X(i) - 3); Canvas.SetTop(m, bottom - 3); _c.Children.Add(m); continue; }
                line.Points.Add(new Point(X(i), Y(pts[i].Value))); var d = new Ellipse { Width = 5, Height = 5, Fill = new SolidColorBrush(blue) }; Canvas.SetLeft(d, X(i) - 2.5); Canvas.SetTop(d, Y(pts[i].Value) - 2.5); _c.Children.Add(d);
            }
            _c.Children.Insert(3, line);
        }
        foreach (var (text, x, anchorRight) in new[] { (pts[0].Label, left, false), (pts[^1].Label, right, true) })
        { var t = new TextBlock { Text = text, FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(170, ink.R, ink.G, ink.B)) }; t.Measure(new Size(200, 20)); Canvas.SetLeft(t, anchorRight ? x - t.DesiredSize.Width : x); Canvas.SetTop(t, h - 16); _c.Children.Add(t); }
    }
}
#endif
