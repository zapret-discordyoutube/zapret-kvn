#if !WPF
using Kvn.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using WPath = Microsoft.UI.Xaml.Shapes.Path;
namespace Kvn.Ui.Controls;

/// Speed chart over the one-hour sample history. Compact mode (dashboard card) draws the last 90 s without axes;
/// full mode adds axes, time ticks, peak markers and a hover crosshair with a tooltip (time, download, upload, ping).
public sealed class TrafficChart : UserControl
{
    readonly Canvas _c = new() { Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)) };
    MainVM? _vm; bool _full, _stale; Point? _hover;
    public bool Full { get => _full; set { _full = value; Refresh(); } }

    public TrafficChart()
    {
        Content = _c; SizeChanged += (_, _) => Refresh(); ActualThemeChanged += (_, _) => Refresh();
        _c.PointerMoved += (_, e) => { _hover = e.GetCurrentPoint(_c).Position; Refresh(); };
        _c.PointerExited += (_, _) => { _hover = null; Refresh(); };
    }
    /// Test hook: place the hover crosshair at a fraction of the plot width (used by the render script).
    public void ShowHoverAt(double fraction) { double L = Left, R = _full ? 20 : 0; _hover = new Point(L + (ActualWidth - L - R) * fraction, ActualHeight * 0.4); Refresh(); }
    public void Attach(MainVM vm)
    {
        _vm = vm; vm.SeriesChanged += Refresh; vm.WindowVisibleChanged += () => { if (vm.WindowVisible && _stale) Refresh(); };
        vm.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(MainVM.ChartRange) or nameof(MainVM.ShowDown) or nameof(MainVM.ShowUp) or nameof(MainVM.SpeedLook)) Refresh(); };
        Refresh();
    }

    int Unit => _vm?.Cfg.SpeedUnitIndex ?? SpeedFormat.Mbit; bool Kbit => Unit == SpeedFormat.Kbit;
    double Left => !_full ? 0 : Kbit ? 74 : 58;   // «1 000 000» needs more room than «1000»
    bool Dark => ActualTheme == ElementTheme.Dark;
    Color Text => Dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 27, 27, 27);
    Color Muted => Dark ? Color.FromArgb(255, 190, 190, 196) : Color.FromArgb(255, 96, 96, 102);
    Color DownC => Dark ? Color.FromArgb(255, 96, 176, 255) : Color.FromArgb(255, 30, 120, 230);
    static readonly Color UpC = Color.FromArgb(255, 46, 194, 126);
    static Color A(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a, 0, 255), c.R, c.G, c.B);
    static double Nice(double v) { double e = Math.Pow(10, Math.Floor(Math.Log10(v))), f = v / e; return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * e; }
    TextBlock Label(string t, double x, double y, Color c, double size = 11, bool right = false, bool center = false, bool bold = false)
    {
        var tb = new TextBlock { Text = t, FontSize = size, Foreground = new SolidColorBrush(c), FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); double w = tb.DesiredSize.Width;
        Canvas.SetLeft(tb, right ? x - w : center ? x - w / 2 : x); Canvas.SetTop(tb, y); _c.Children.Add(tb); return tb;
    }

    void Refresh()
    {
        if (_vm == null) return;
        if (!_vm.WindowVisible) { _stale = true; return; }   // a hidden or minimised window draws nothing: the chart was rebuilt every second in the tray (10-36 ms of the window thread each time, owner journal 2026-12-06); drawn once when it is seen again
        _stale = false; double W = ActualWidth, H = ActualHeight; if (W < 40 || H < 30) return; _c.Children.Clear(); _c.Width = W; _c.Height = H;
        double L = Left, R = _full ? 20 : 0, T = _full ? 30 : 6, B = _full ? 32 : 6, pw = W - L - R, ph = H - T - B;
        double range = _full ? _vm.RangeSeconds : 90; var now = DateTime.Now; var from = now.AddSeconds(-range);
        var all = _vm.Stats.Samples; int first = all.Count; for (int i = all.Count - 1; i >= 0 && all[i].At >= from; i--) first = i;
        int n = all.Count - first; bool showD = !_full || _vm.ShowDown, showU = !_full || _vm.ShowUp;
        double max = Kbit ? 0.1 : 10; for (int i = first; i < all.Count; i++) { if (showD) max = Math.Max(max, all[i].Down); if (showU) max = Math.Max(max, all[i].Up); }
        double step = Nice(max * 1.08 / 4); int steps = (int)Math.Ceiling(max * 1.08 / step); double ymax = step * steps;
        double X(DateTime t) => L + (t - from).TotalSeconds / range * pw; double Y(double v) => T + ph - v / ymax * ph;
        // grid + value labels
        for (int i = 0; i <= steps; i++)
        {
            double y = Y(i * step); _c.Children.Add(new Line { X1 = L, X2 = L + pw, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(A(Muted, i == 0 ? 90 : 38)), StrokeThickness = 1 });
            if (_full) Label(Kbit ? SpeedFormat.Number(i * step, Unit) : i * step % 1 == 0 ? $"{i * step:0}" : $"{i * step:0.0}", L - 8, y - 8, Muted, 11, right: true);
        }
        if (_full)
        {
            Label(SpeedFormat.Unit(Unit), L - 52, T - 30, Muted, 11);
            for (int i = 0; i <= 6; i++) { double x = L + pw * i / 6; var t = from.AddSeconds(range * i / 6); _c.Children.Add(new Line { X1 = x, X2 = x, Y1 = T, Y2 = T + ph, Stroke = new SolidColorBrush(A(Muted, 22)), StrokeThickness = 1 }); Label(t.ToString(range <= 900 ? "HH:mm:ss" : "HH:mm"), x, T + ph + 8, Muted, 11, center: true); }
        }
        if (n < 2) { Label("Нет данных: подключитесь, чтобы увидеть график", L + pw / 2, T + ph / 2 - 8, Muted, 13, center: true); return; }
        int stride = Math.Max(1, (int)Math.Ceiling(n / Math.Max(1.0, pw)));
        // The points are counted in a plain list and handed to the framework once. The area used to be read back point by point from the native collection, and a user's 1.0.3 ended with an access violation in that very statement, five times
        // (Windows journal: ZapretKVN.dll +933d2 = the point that closes the area; why only on that PC is not known).
        List<Point> Pts(Func<Reading, double> v) { var p = new List<Point>(n / stride + 4); for (int i = first; i < all.Count; i += stride) p.Add(new Point(X(all[i].At), Y(v(all[i])))); var last = all[^1]; p.Add(new Point(X(last.At), Y(v(last)))); return p; }
        static PointCollection Drawn(List<Point> points) { var c = new PointCollection(); foreach (var p in points) c.Add(p); return c; }
        if (showD)
        {
            var pd = Pts(s => s.Down); double floor = T + ph; var area = new List<Point>(pd) { new(pd[^1].X, floor), new(pd[0].X, floor) };
            _c.Children.Add(new Polygon { Points = Drawn(area), Fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1), GradientStops = { new GradientStop { Color = A(DownC, 100), Offset = 0 }, new GradientStop { Color = A(DownC, 0), Offset = 1 } } } });
            _c.Children.Add(new Polyline { Points = Drawn(pd), Stroke = new SolidColorBrush(DownC), StrokeThickness = _full ? 2 : 2.5, StrokeLineJoin = PenLineJoin.Round });
        }
        if (showU) _c.Children.Add(new Polyline { Points = Drawn(Pts(s => s.Up)), Stroke = new SolidColorBrush(UpC), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
        if (_full) PeakMarker(all, first, showD, showU, X, Y, L, pw, T);
        if (_hover is { } h && h.X >= L && h.X <= L + pw && h.Y >= T - 4 && h.Y <= T + ph + 4) Hover(all, first, h, from, range, L, pw, T, ph, showD, showU, X, Y, W);
    }

    void PeakMarker(IReadOnlyList<Reading> all, int first, bool showD, bool showU, Func<DateTime, double> X, Func<double, double> Y, double L, double pw, double T)
    {
        Reading? pd = null, pu = null; for (int i = first; i < all.Count; i++) { if (pd == null || all[i].Down > pd.Down) pd = all[i]; if (pu == null || all[i].Up > pu.Up) pu = all[i]; }
        void Mark(Reading s, double v, Color col, string tx) { double x = X(s.At), y = Y(v); _c.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(A(col, 60)), Stroke = new SolidColorBrush(col), StrokeThickness = 2, Margin = new Thickness(x - 5, y - 5, 0, 0) });
            var tb = Label(tx, Math.Min(Math.Max(x, L + 40), L + pw - 40), Math.Max(T - 4, y - 24), col, 11, center: true, bold: true); }
        if (showD && pd != null && pd.Down > 0) Mark(pd, pd.Down, DownC, $"пик ↓ {SpeedFormat.Number(pd.Down, Unit)}");
        if (showU && pu != null && pu.Up > 0) Mark(pu, pu.Up, UpC, $"пик ↑ {SpeedFormat.Number(pu.Up, Unit)}");
    }

    void Hover(IReadOnlyList<Reading> all, int first, Point h, DateTime from, double range, double L, double pw, double T, double ph, bool showD, bool showU, Func<DateTime, double> X, Func<double, double> Y, double W)
    {
        var t = from.AddSeconds((h.X - L) / pw * range); int best = first; double bd = double.MaxValue;
        for (int i = first; i < all.Count; i++) { double d = Math.Abs((all[i].At - t).TotalSeconds); if (d < bd) { bd = d; best = i; } }
        var s = all[best]; double x = X(s.At);
        _c.Children.Add(new Line { X1 = x, X2 = x, Y1 = T, Y2 = T + ph, Stroke = new SolidColorBrush(A(Text, 120)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 } });
        void Dot(double v, Color c) => _c.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(c), Stroke = new SolidColorBrush(Dark ? Color.FromArgb(255, 40, 40, 40) : Colors_White), StrokeThickness = 2, Margin = new Thickness(x - 4.5, Y(v) - 4.5, 0, 0) });
        if (showD) Dot(s.Down, DownC); if (showU) Dot(s.Up, UpC);
        var sp = new StackPanel { Spacing = 3 };
        sp.Children.Add(new TextBlock { Text = s.At.ToString("dd.MM.yyyy HH:mm:ss"), FontSize = 11, Foreground = new SolidColorBrush(Muted) });
        if (showD) sp.Children.Add(new TextBlock { Text = $"↓ Загрузка  {SpeedFormat.WithUnit(s.Down, Unit)}", FontSize = 13, Foreground = new SolidColorBrush(DownC), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (showU) sp.Children.Add(new TextBlock { Text = $"↑ Отдача  {SpeedFormat.WithUnit(s.Up, Unit)}", FontSize = 13, Foreground = new SolidColorBrush(UpC), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        sp.Children.Add(new TextBlock { Text = $"Пинг  {s.Ping} мс", FontSize = 12, Foreground = new SolidColorBrush(Text) });
        var tip = new Border { Child = sp, Padding = new Thickness(12, 8, 12, 9), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(A(Muted, 90)), Background = new SolidColorBrush(Dark ? Color.FromArgb(245, 44, 44, 44) : Color.FromArgb(245, 255, 255, 255)) };
        tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); double tw = tip.DesiredSize.Width, th = tip.DesiredSize.Height;
        double tx = x + 16 + tw > W - 4 ? x - 16 - tw : x + 16, ty = Math.Min(Math.Max(T, h.Y - th / 2), T + ph - th);
        Canvas.SetLeft(tip, tx); Canvas.SetTop(tip, ty); _c.Children.Add(tip);
    }
    static readonly Color Colors_White = Color.FromArgb(255, 255, 255, 255);
}
#endif
