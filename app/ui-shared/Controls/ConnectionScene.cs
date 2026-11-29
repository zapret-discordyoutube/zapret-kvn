#if !WPF
using System.Diagnostics;
using Kvn.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using WPath = Microsoft.UI.Xaml.Shapes.Path;
using Comp = Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
namespace Kvn.Ui.Controls;

/// "This PC <-> sphere <-> server": the tunnel the traffic flows through. Ported from the Python ConnectionScene and
/// ConnectionOrb (dot-grid map, tunnel that heats with load, down/up particles, comet while connecting, breathing glow,
/// satellites, server pulse, connect burst). Time based, and the frame callback unsubscribes itself at rest.
public sealed class ConnectionScene : UserControl
{
    /// Traffic level (0..1, a log scale) from which the picture counts as busy: about 100 kB/s. Below it the picture is calm. The app's own background probes alone are a few kB/s and used to keep the picture at 58 frames a second for as long as the VPN was up.
    const double LiveLevel = 0.25;
    /// Frames drawn since the start (the journal prints the difference once a minute).
    public static long FramesDrawn;
    // What drawing costs, for the minute summary of the journal: frames, the sum and the worst time of one frame (stopwatch ticks), and how many of them were the busy 'lively' kind.
    static long _frameTicks, _worstTicks, _livelyFrames; static readonly object StatsGate = new();
    public static string? TakeFrameSummary(long framesBefore, out long framesNow)
    {
        framesNow = Interlocked.Read(ref FramesDrawn); long n = framesNow - framesBefore, ticks, worst, lively; lock (StatsGate) { ticks = _frameTicks; worst = _worstTicks; lively = _livelyFrames; _frameTicks = _worstTicks = _livelyFrames = 0; }
        if (n <= 0) return null; double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return $"рисование картинки подключения: {n} кадров за минуту (из них «живых», при трафике или наведении: {lively}), в среднем {ticks * f / n:0.##} мс на кадр, самый долгий {worst * f:0.#} мс, всего {ticks * f:0} мс = {ticks * f / 600:0.#} % одного ядра";
    }
    const double D = 168, R = D / 2 - 4, BadgeR = 28, SceneH = D + 36;
    const double BreathS = 3.2, SpinS = 1.15, PulseS = 1.5, BurstS = 1.1, LevelCap = 125_000_000, LevelFloor = 2.0, LoadFrom = 0.38;
    static readonly (double orbit, double period, double phase, double dot)[] Sats = { (0.92, 9.0, 0, 3.2), (0.92, 9.0, Math.PI, 2.4), (0.64, 5.5, Math.PI / 2, 2.2) };
    static readonly (bool down, int count, double offset)[] Lanes = { (true, 14, 0.0), (false, 10, 0.37) };

    readonly Canvas _c = new() { Height = SceneH };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Windows.UI.ViewManagement.UISettings _ui = new();
    MainVM? _vm; string _state = "off"; Color _cur, _tgt; double _lastS, _level, _phDown, _phUp, _burstAt = -10, _w;
    bool _hover, _pressed, _running, _loaded;
    Point[] _samples = Array.Empty<Point>();
    // The traffic-driven look (owner 2026-11-29: «prettier, and dynamically dependent on the traffic speed»): each direction has its own smoothed level; the light streaks, the orbits and the ripples all follow it continuously, never in steps.
    double _lvDown, _lvUp, _rippleAcc; readonly double[] _satAng = { Sats[0].phase, Sats[1].phase, Sats[2].phase }; readonly Ellipse[] _ripple = { new(), new(), new() }; readonly double[] _rippleAt = { -10, -10, -10 };
    readonly GradientStop _dn0 = new() { Offset = 0 }, _dn1 = new() { Offset = 1 }, _up0 = new() { Offset = 0 }, _up1 = new() { Offset = 1 };
    readonly LinearGradientBrush _streakDown, _streakUp; readonly SolidColorBrush _rippleBrush = new();

    // layers
    readonly Ellipse _bgGlow = new(); readonly GradientStop _bgA = new() { Offset = 0 }, _bgB = new() { Offset = 0.55 }, _bgC = new() { Offset = 1 };
    readonly WPath[] _grid = { new(), new(), new(), new() };
    readonly WPath _dash = new(), _wide = new(), _hot = new(), _core = new();
    readonly Ellipse _badgeL = new(), _badgeR = new(), _pulse = new();
    readonly FontIcon _glyphL = new() { Glyph = "", FontSize = 22 }, _glyphR = new() { Glyph = "", FontSize = 22 };
    readonly Border _flagBox = new() { Width = (BadgeR - 4) * 2, Height = (BadgeR - 4) * 2, CornerRadius = new CornerRadius(BadgeR - 4), Visibility = Visibility.Collapsed };
    readonly Image _flagImg = new() { Stretch = Stretch.UniformToFill };
    readonly TextBlock _capL = new() { Text = "Этот ПК", FontSize = 12, TextAlignment = TextAlignment.Center }, _capR = new() { Text = "Сервер", FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly List<(Ellipse halo, Ellipse core, bool down, int i, int n, double off)> _parts = new();
    readonly Ellipse[] _probe = new Ellipse[10]; readonly Ellipse[] _burst = { new(), new() };
    readonly Ellipse _orbGlow = new(), _track = new(), _ring = new(), _disc = new(), _focus = new();
    readonly GradientStop _ogA = new() { Offset = 0.45 }, _ogB = new() { Offset = 1 };
    readonly Canvas _comet = new(); readonly RotateTransform _cometRot = new(); readonly WPath[] _arcs = new WPath[6];
    readonly Ellipse[] _satHalo = new Ellipse[3], _satDot = new Ellipse[3];
    readonly Canvas _icon = new(); readonly WPath _iconArc = new(), _iconLine = new();
    readonly SolidColorBrush _stateBrush = new(), _mutedBrush = new(), _textBrush = new(), _upBrush = new(), _downBrush = new();
    // one brush object per use, its colour changed in place: a frame must not allocate brushes (it ran 30-58 times a second for as long as the VPN was up)
    readonly SolidColorBrush _hotBrush = new(), _coreBrush = new(), _ringBrush = new(), _badgeFill = new(), _partDown = new(), _partUp = new(), _burstBrush = new(), _discFill = new(), _discStroke = new(), _iconBrush = new();

    public ConnectionScene()
    {
        _streakDown = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), GradientStops = { _dn0, _dn1 } };   // bright at the head (left: the download runs to this PC), fading to the tail
        _streakUp = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), GradientStops = { _up0, _up1 } };       // bright at the head (right: the upload runs to the server)
        Content = _c; Height = SceneH; IsTabStop = true; UseSystemFocusVisuals = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Кнопка подключения");
        // background glow (ellipse, fades before the scene edges)
        _bgGlow.Fill = new RadialGradientBrush { GradientStops = { _bgA, _bgB, _bgC } }; _c.Children.Add(_bgGlow);
        foreach (var g in _grid) _c.Children.Add(g);
        foreach (var p in new[] { _dash, _wide, _hot, _core }) { p.StrokeStartLineCap = p.StrokeEndLineCap = PenLineCap.Round; _c.Children.Add(p); }
        _dash.StrokeDashArray = new DoubleCollection { 1.5, 2 }; _dash.StrokeThickness = 2;
        foreach (var b in new[] { _badgeL, _badgeR }) { b.Width = b.Height = BadgeR * 2; b.StrokeThickness = 1.4; _c.Children.Add(b); }
        _c.Children.Add(_glyphL); _c.Children.Add(_glyphR); _flagBox.Child = _flagImg; _c.Children.Add(_flagBox); _c.Children.Add(_capL); _c.Children.Add(_capR);
        foreach (var lane in Lanes) for (int i = 0; i < lane.count; i++)
            { var h = new Ellipse(); var k = new Ellipse { RenderTransform = new RotateTransform(), RenderTransformOrigin = new Point(0.5, 0.5) }; _c.Children.Add(h); _c.Children.Add(k); _parts.Add((h, k, lane.down, i, lane.count, lane.offset)); }
        for (int i = 0; i < _probe.Length; i++) { _probe[i] = new Ellipse(); _c.Children.Add(_probe[i]); }
        _pulse.StrokeThickness = 1.5; _c.Children.Add(_pulse);
        foreach (var b in _burst) { b.StrokeThickness = 2; _c.Children.Add(b); }
        foreach (var r in _ripple) { r.StrokeThickness = 1.6; r.Opacity = 0; _c.Children.Add(r); }
        // orb
        _orbGlow.Fill = new RadialGradientBrush { GradientStops = { _ogA, _ogB } }; _c.Children.Add(_orbGlow);
        _track.StrokeThickness = 3; _ring.StrokeThickness = 3; _c.Children.Add(_track); _c.Children.Add(_ring);
        _comet.RenderTransform = _cometRot; _c.Children.Add(_comet);
        for (int i = 0; i < 6; i++) { _arcs[i] = new WPath { StrokeThickness = 3.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }; _comet.Children.Add(_arcs[i]); }
        for (int i = 0; i < 3; i++) { _satHalo[i] = new Ellipse(); _satDot[i] = new Ellipse(); _c.Children.Add(_satHalo[i]); _c.Children.Add(_satDot[i]); }
        _disc.StrokeThickness = 1.2; _c.Children.Add(_disc);
        foreach (var p in new[] { _iconArc, _iconLine }) { p.StrokeStartLineCap = p.StrokeEndLineCap = PenLineCap.Round; _icon.Children.Add(p); }
        _c.Children.Add(_icon);
        _focus.StrokeThickness = 2; _focus.StrokeDashArray = new DoubleCollection { 1, 2 }; _focus.Visibility = Visibility.Collapsed; _c.Children.Add(_focus);
        // brushes
        foreach (var e in new[] { _badgeL, _badgeR, _pulse, _track, _ring, _disc, _focus }) { }
        _ring.Stroke = _stateBrush; _disc.Stroke = _stateBrush; _iconArc.Stroke = _stateBrush; _iconLine.Stroke = _stateBrush;
        _core.Stroke = _stateBrush; _wide.Stroke = _stateBrush; _hot.Stroke = _stateBrush; _pulse.Stroke = _stateBrush; _badgeR.Stroke = _mutedBrush; _badgeL.Stroke = _mutedBrush;
        _track.Stroke = _mutedBrush; _dash.Stroke = _mutedBrush; _focus.Stroke = _textBrush;
        _capL.Foreground = _textBrush; _capR.Foreground = _textBrush; _glyphL.Foreground = _textBrush; _glyphR.Foreground = _textBrush;
        _cur = _tgt = Grey();
        SizeChanged += (_, e) => Layout(e.NewSize.Width);
        Loaded += (_, _) => { _loaded = true; Layout(ActualWidth); Recolor(); Kick(); };
        Unloaded += (_, _) => { _loaded = false; Stop(); StopLoops(); };
        ActualThemeChanged += (_, _) => { Recolor(); Layout(_w); Kick(); };
        PointerMoved += OnMove; PointerPressed += OnDown; PointerReleased += OnUp; PointerExited += (_, _) => { _hover = false; _pressed = false; SetCursor(false); Kick(); };
        KeyDown += (_, e) => { if (e.Key is VirtualKey.Enter or VirtualKey.Space) { _vm?.ConnectCmd.Execute(null); e.Handled = true; } };
        GotFocus += (_, _) => { _focus.Visibility = FocusState == FocusState.Keyboard ? Visibility.Visible : Visibility.Collapsed; };
        LostFocus += (_, _) => _focus.Visibility = Visibility.Collapsed;
    }

    public void Attach(MainVM vm)
    {
        _vm = vm; vm.Log("INFO", "ui", "Отрисовка: " + GpuInfo.Summary + (GpuInfo.Hardware ? " — спокойная картинка идёт на видеокарте" : " — без видеокарты картинка рисуется редко, чтобы не греть процессор")); vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainVM.StateKey)) SetState(vm.StateKey); if (e.PropertyName == nameof(MainVM.CurrentName)) _capR.Text = vm.CurrentName; if (e.PropertyName == nameof(MainVM.CurrentCountry)) SetFlag(vm.CurrentCountry); if (_loopsOn && e.PropertyName is nameof(MainVM.DownValue) or nameof(MainVM.UpValue) && TrafficLevel(Math.Max(vm.DownValue, vm.UpValue) * 125_000) > LiveLevel * 1.2) Kick(); };
        _capR.Text = vm.CurrentName; SetFlag(vm.CurrentCountry); _state = vm.StateKey; _tgt = StateColor(); _cur = _tgt; Kick();
    }
    void SetFlag(string cc) { var img = Kvn.Ui.FlagImageConverter.For(cc); _flagImg.Source = img; _flagBox.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed; _glyphR.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible; }
    void SetState(string s)
    { using var _span = Kvn.Domain.Tracing.Begin("картинка", "SetState", detailMs: 15);
        if (s == _state) return;
        if (s == "on" && _state != "on") _burstAt = _clock.Elapsed.TotalSeconds; else if (s != "on") _burstAt = -10;
        _state = s; _tgt = StateColor(); Kick();
    }

    // ---- colours ----
    bool Dark => ActualTheme == ElementTheme.Dark;
    static Color Grey() => Color.FromArgb(255, 142, 142, 147);
    Color Accent() { var a = _ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent); return Dark ? _ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentLight2) : a; }
    static readonly Color Green = Color.FromArgb(255, 46, 194, 126);
    Color StateColor() => _state switch { "on" => Green, "connecting" or "stopping" => Accent(), _ => Grey() };
    static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), c.R, c.G, c.B);
    static Color Mix(Color a, Color b, double t) => Color.FromArgb(255, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    void Recolor()
    {
        _textBrush.Color = Dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 27, 27, 27);
        _mutedBrush.Color = Dark ? Color.FromArgb(255, 200, 200, 205) : Color.FromArgb(255, 90, 90, 95);
        _upBrush.Color = Green; _downBrush.Color = Dark ? Accent() : Color.FromArgb(255, 30, 120, 230);
        _tgt = StateColor();
    }

    // ---- geometry ----
    Point Left => new(Math.Max(56, Math.Min(_w * 0.14, 150)), SceneH / 2 - 6);
    Point Right => new(_w - Math.Max(56, Math.Min(_w * 0.14, 150)), SceneH / 2 - 6);
    static Point Bez(Point p0, Point p1, Point p2, Point p3, double t) { double u = 1 - t; return new(u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X, u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y); }
    void Layout(double w)
    { using var _span = Kvn.Domain.Tracing.Begin("картинка", "Layout", detailMs: 15);
        if (w < 50) return; if (_loopsOn) StopLoops(); _w = w; double h = SceneH, cx = w / 2, cy = h / 2; var l = Left; var r = Right;
        Place(_bgGlow, cx, cy, h * 2.2 / 2, h / 2);
        // dot grid with a vignette towards the edges (4 opacity tiers)
        var groups = new GeometryGroup[] { new(), new(), new(), new() };
        for (double x = 11; x < w; x += 22) for (double y = 11; y < h; y += 22)
            { double f = 1 - Math.Sqrt(Math.Pow((x - cx) / (w / 2), 2) + Math.Pow((y - cy) / (h / 2), 2)); if (f <= 0.04) continue; double a = 30 * Math.Pow(f, 1.5); int t = a < 5 ? 0 : a < 12 ? 1 : a < 20 ? 2 : 3; groups[t].Children.Add(new EllipseGeometry { Center = new Point(x, y), RadiusX = 0.9, RadiusY = 0.9 }); }
        for (int i = 0; i < 4; i++) { _grid[i].Data = groups[i]; _grid[i].Fill = _mutedBrush; _grid[i].Opacity = new[] { 0.10, 0.2, 0.33, 0.5 }[i] * 0.6; }
        // tunnel
        var s = new Point(l.X + BadgeR + 6, l.Y); var e = new Point(r.X - BadgeR - 6, r.Y); var m = new Point((s.X + e.X) / 2, l.Y); double bend = 14;
        var c1 = new Point(s.X + (m.X - s.X) * 0.5, s.Y - bend); var c2 = new Point(m.X - (m.X - s.X) * 0.35, m.Y + bend * 0.6);
        var c3 = new Point(m.X + (e.X - m.X) * 0.35, m.Y - bend * 0.6); var c4 = new Point(e.X - (e.X - m.X) * 0.5, e.Y + bend);
        PathGeometry Geo() { var fig = new PathFigure { StartPoint = s, IsClosed = false }; fig.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = m }); fig.Segments.Add(new BezierSegment { Point1 = c3, Point2 = c4, Point3 = e }); var g = new PathGeometry(); g.Figures.Add(fig); return g; }
        foreach (var p in new[] { _dash, _wide, _hot, _core }) p.Data = Geo();   // one geometry instance per path (WinUI forbids sharing)
        // arc-length resampling (160 points)
        var dense = new List<Point>(); for (int i = 0; i <= 400; i++) dense.Add(i <= 200 ? Bez(s, c1, c2, m, i / 200.0) : Bez(m, c3, c4, e, (i - 200) / 200.0));
        var cum = new double[dense.Count]; for (int i = 1; i < dense.Count; i++) cum[i] = cum[i - 1] + Math.Sqrt(Math.Pow(dense[i].X - dense[i - 1].X, 2) + Math.Pow(dense[i].Y - dense[i - 1].Y, 2));
        _samples = new Point[160]; int j = 0; for (int i = 0; i < 160; i++) { double target = cum[^1] * i / 159; while (j < cum.Length - 2 && cum[j + 1] < target) j++; _samples[i] = dense[j]; }
        // badges
        Place(_badgeL, l.X, l.Y, BadgeR); Place(_badgeR, r.X, r.Y, BadgeR);
        Canvas.SetLeft(_flagBox, r.X - (BadgeR - 4)); Canvas.SetTop(_flagBox, r.Y - (BadgeR - 4)); Canvas.SetLeft(_glyphL, l.X - 11); Canvas.SetTop(_glyphL, l.Y - 12); Canvas.SetLeft(_glyphR, r.X - 11); Canvas.SetTop(_glyphR, r.Y - 12);
        double cw = Math.Min(170, Math.Max(90, Math.Min(l.X * 2 - 8, (w - r.X) * 2 - 8))); _capL.Width = _capR.Width = cw;
        Canvas.SetLeft(_capL, l.X - cw / 2); Canvas.SetTop(_capL, l.Y + BadgeR + 6); Canvas.SetLeft(_capR, r.X - cw / 2); Canvas.SetTop(_capR, r.Y + BadgeR + 6);
        // orb
        Place(_orbGlow, cx, cy, R); Place(_track, cx, cy, R * 0.78); Place(_ring, cx, cy, R * 0.78);
        Canvas.SetLeft(_comet, cx); Canvas.SetTop(_comet, cy); double rr = R * 0.78, step = 110.0 / 6;
        for (int i = 0; i < 6; i++) { double a0 = -(i + 1) * step * Math.PI / 180, a1 = -i * step * Math.PI / 180; var f2 = new PathFigure { StartPoint = new Point(rr * Math.Cos(a0), rr * Math.Sin(a0)) };
            f2.Segments.Add(new ArcSegment { Point = new Point(rr * Math.Cos(a1), rr * Math.Sin(a1)), Size = new Size(rr, rr), SweepDirection = SweepDirection.Clockwise, IsLargeArc = false }); var g2 = new PathGeometry(); g2.Figures.Add(f2); _arcs[i].Data = g2; }
        Place(_focus, cx, cy, R * 0.5 + 5); LayoutIcon(); Canvas.SetLeft(_c, 0); _c.Width = w;
        Frame(true);
    }
    void LayoutIcon()
    {
        double cx = _w / 2, cy = SceneH / 2, disc = R * (_pressed ? 0.47 : 0.5), r = disc * 0.42; Canvas.SetLeft(_icon, cx); Canvas.SetTop(_icon, cy + disc * 0.04);
        var f = new PathFigure { StartPoint = new Point(-0.5 * r, -0.866 * r) }; f.Segments.Add(new ArcSegment { Point = new Point(0.5 * r, -0.866 * r), Size = new Size(r, r), SweepDirection = SweepDirection.Counterclockwise, IsLargeArc = true });
        var g = new PathGeometry(); g.Figures.Add(f); _iconArc.Data = g; _iconArc.StrokeThickness = _iconLine.StrokeThickness = Math.Max(2, disc * 0.085);
        var f2 = new PathFigure { StartPoint = new Point(0, -r * 1.18) }; f2.Segments.Add(new LineSegment { Point = new Point(0, -r * 0.05) }); var g2 = new PathGeometry(); g2.Figures.Add(f2); _iconLine.Data = g2;
    }
    void Place(FrameworkElement e, double x, double y, double r) => Place(e, x, y, r, r);
    // An element is moved with its composition TRANSLATION, not with Canvas.Left/Top: a layout property makes the canvas measure and arrange again for every one of the ~60 elements on every frame (that was ~11 ms of
    // UI-thread time per frame, 22 % of a core at 20 frames), a translation only changes the visual. The size is written only when it really changes.
    readonly HashSet<FrameworkElement> _translated = new();
    // layout position, written only when it changes (an element that also has a scale transform: a translation and a centre point cannot be used together)
    static void PlaceFixed(FrameworkElement e, double x, double y, double r) { double d = r * 2; if (e.Width != d) e.Width = d; if (e.Height != d) e.Height = d; if (Canvas.GetLeft(e) != x - r) Canvas.SetLeft(e, x - r); if (Canvas.GetTop(e) != y - r) Canvas.SetTop(e, y - r); }
    void Place(FrameworkElement e, double x, double y, double rx, double ry)
    {
        double w = rx * 2, h = ry * 2; if (e.Width != w) e.Width = w; if (e.Height != h) e.Height = h;
        if (_translated.Add(e)) { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(e, true); Canvas.SetLeft(e, 0); Canvas.SetTop(e, 0); }
        e.Translation = new System.Numerics.Vector3((float)(x - rx), (float)(y - ry), 0);
    }

    // ---- input ----
    bool InButton(Point p) => Math.Sqrt(Math.Pow(p.X - _w / 2, 2) + Math.Pow(p.Y - SceneH / 2, 2)) <= R * 0.62;
    void SetCursor(bool hand) => ProtectedCursor = InputSystemCursor.Create(hand ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);
    void OnMove(object s, PointerRoutedEventArgs e) { bool h = InButton(e.GetCurrentPoint(this).Position); if (h != _hover) { _hover = h; SetCursor(h); Kick(); } }
    void OnDown(object s, PointerRoutedEventArgs e) { if (InButton(e.GetCurrentPoint(this).Position)) { _pressed = true; CapturePointer(e.Pointer); Focus(FocusState.Pointer); LayoutIcon(); Kick(); } }
    void OnUp(object s, PointerRoutedEventArgs e) { bool was = _pressed; _pressed = false; ReleasePointerCapture(e.Pointer); LayoutIcon(); if (was && InButton(e.GetCurrentPoint(this).Position)) _vm?.ConnectCmd.Execute(null); Kick(); }

    // ---- frames ----
    // ---- the calm picture on the compositor ----
    bool _loopsOn; double _calmSince = -1; readonly List<(Comp.Visual V, string Prop, FrameworkElement El)> _loops = new();
    // The hand-over of the calm picture to compositor loops is OFF (owner 2026-11-29: satellites were seen drifting at the far right of the card on his GPU PC). Those loops were the one path that ran only with a real GPU, so it was never seen on the test machine, and the
    // picture the loops left behind could differ from the one the frame code draws (an animated value outliving the loop that made it). One path for everyone: the frame code draws the picture, at a few frames a second when nothing moves; measured on the owner's PC a frame
    // costs 0.1-0.2 ms, so the calm picture is a fraction of a percent of a core and the loops saved nothing worth the risk. `StartLoops/StopLoops` stay in the file for a future composition rewrite that can be checked on a GPU.
    bool Calm(double now) => false;
    /// Satellites, glow and pulse ring as looping compositor animations that continue exactly where the time-based code left them (same formulas, same clock), so nothing jumps when the app takes over again.
    void StartLoops(double now)
    { using var _span = Kvn.Domain.Tracing.Begin("картинка", "StartLoops", detailMs: 15);
        if (_loopsOn || _w < 50) return; _loopsOn = true;
        var comp = ElementCompositionPreview.GetElementVisual(_c).Compositor; var lin = comp.CreateLinearEasingFunction(); double cx = _w / 2, cy = SceneH / 2; const int N = 48;
        for (int i = 0; i < 3; i++)
        {
            var (orbit, period, phase, dot) = Sats[i]; double a0 = phase + 2 * Math.PI * now / period;
            foreach (var (el, rx) in new (FrameworkElement, double)[] { (_satHalo[i], dot * 2.2), (_satDot[i], dot) })
            {
                var v = ElementCompositionPreview.GetElementVisual(el); var a = comp.CreateVector3KeyFrameAnimation();
                for (int k = 0; k <= N; k++) { double ang = a0 + 2 * Math.PI * k / N; a.InsertKeyFrame((float)k / N, new Vector3((float)(cx + Math.Cos(ang) * R * orbit - rx), (float)(cy + Math.Sin(ang) * R * orbit - rx), 0), lin); }
                a.Duration = TimeSpan.FromSeconds(period); a.IterationBehavior = Comp.AnimationIterationBehavior.Forever; v.StartAnimation("Translation", a); _loops.Add((v, "Translation", el));
            }
        }
        {
            var v = ElementCompositionPreview.GetElementVisual(_orbGlow); var a = comp.CreateScalarKeyFrameAnimation();
            for (int k = 0; k <= 16; k++) { double breath = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (now + BreathS * k / 16) / BreathS); a.InsertKeyFrame(k / 16f, (float)((55 + 45 * breath) / 100), lin); }
            a.Duration = TimeSpan.FromSeconds(BreathS); a.IterationBehavior = Comp.AnimationIterationBehavior.Forever; v.StartAnimation("Opacity", a); _loops.Add((v, "Opacity", _orbGlow));
        }
        {
            double rmax = BadgeR * 1.45; var v = ElementCompositionPreview.GetElementVisual(_pulse); v.CenterPoint = new Vector3((float)rmax, (float)rmax, 0);
            var sc = comp.CreateVector3KeyFrameAnimation(); sc.InsertKeyFrame(0, new Vector3(1 / 1.45f, 1 / 1.45f, 1), lin); sc.InsertKeyFrame(1, new Vector3(1, 1, 1), lin); sc.Duration = TimeSpan.FromSeconds(PulseS * 2); sc.IterationBehavior = Comp.AnimationIterationBehavior.Forever;
            var op = comp.CreateScalarKeyFrameAnimation(); op.InsertKeyFrame(0, 120f / 255, lin); op.InsertKeyFrame(1, 0, lin); op.Duration = TimeSpan.FromSeconds(PulseS * 2); op.IterationBehavior = Comp.AnimationIterationBehavior.Forever;
            v.StartAnimation("Scale", sc); v.StartAnimation("Opacity", op); _loops.Add((v, "Scale", _pulse)); _loops.Add((v, "Opacity", _pulse));
        }
    }
    void StopLoops()
    { using var _span = Kvn.Domain.Tracing.Begin("картинка", "StopLoops", detailMs: 15);
        if (!_loopsOn) return; _loopsOn = false;
        foreach (var (v, prop, el) in _loops) { v.StopAnimation(prop); if (prop == "Opacity") v.Opacity = (float)el.Opacity; else if (prop == "Scale") v.Scale = Vector3.One; }
        _loops.Clear();
    }
    // Two ways to be driven: `CompositionTarget.Rendering` (once per display frame, 58 frames a second at most) while something moves (traffic, the pointer, connecting, the connect burst), and a plain dispatcher TIMER (20 frames a second, 5 when another
    // program has the focus) when the connected picture is calm. The Rendering event keeps the window producing frames at the screen's refresh rate for as long as it is subscribed (170 Hz on the owner's screen), which is what a calm picture must not do.
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _calmTimer; bool _timerMode;
    void Kick() { if (_loopsOn) StopLoops(); if (_timerMode) { StopTimer(); _running = false; } if (_loaded && !_running) { _running = true; _lastS = _clock.Elapsed.TotalSeconds; CompositionTarget.Rendering += OnFrame; } }
    void StopTimer() { _calmTimer?.Stop(); _timerMode = false; }
    void Stop() { if (_running) { CompositionTarget.Rendering -= OnFrame; _running = false; } StopTimer(); }
    void ToTimer(double interval)
    {
        if (!_running || _timerMode || DispatcherQueue is null) return;
        CompositionTarget.Rendering -= OnFrame; _calmTimer ??= CreateCalmTimer(); _calmTimer.Interval = TimeSpan.FromSeconds(interval); _timerMode = true; _calmTimer.Start();
    }
    Microsoft.UI.Dispatching.DispatcherQueueTimer CreateCalmTimer() { var t = DispatcherQueue.CreateTimer(); t.IsRepeating = true; t.Tick += (_, _) => OnCalmTick(); return t; }
    void OnCalmTick()
    {
        using var _span = Kvn.Domain.Tracing.Begin("картинка", "кадр (спокойный)", detailMs: 12);
        if (!_timerMode) return; if (XamlRoot is { IsHostVisible: false }) { _lastS = _clock.Elapsed.TotalSeconds; return; }
        double now = _clock.Elapsed.TotalSeconds; bool lively = IsLively(now);
        long ft0 = System.Diagnostics.Stopwatch.GetTimestamp(); Frame(false); long ft = System.Diagnostics.Stopwatch.GetTimestamp() - ft0; lock (StatsGate) { _frameTicks += ft; if (ft > _worstTicks) _worstTicks = ft; if (lively) _livelyFrames++; }
        if (!_running) return;   // the frame stopped the scene (the picture of a disconnected state has settled)
        if (lively || _state != "on") { StopTimer(); CompositionTarget.Rendering += OnFrame; _lastS = now; }   // something moves again: back to the display-synchronised drive
        else { double want = CalmInterval(); if (Math.Abs(_calmTimer!.Interval.TotalSeconds - want) > 0.001) _calmTimer.Interval = TimeSpan.FromSeconds(want); }
    }
    bool IsLively(double now) => _level > LiveLevel || _pressed || _hover || _state is "connecting" or "stopping" || now - _burstAt < BurstS + 0.1;
    double CalmInterval() => _vm is { WindowActive: false } ? 1.0 / 5 : 1.0 / (GpuInfo.Hardware ? 20 : 6);
    // The scene used to be redrawn on every composition frame for as long as the VPN was connected (the owner saw 3 % CPU at idle). Now: no drawing at all while the window is hidden or minimised,
    // 30 frames a second while the picture is calm, 60 only while real traffic makes the flow worth it.
    double _lastDraw;
    void OnFrame(object? s, object e)
    { using var _span = Kvn.Domain.Tracing.Begin("картинка", "кадр", detailMs: 12);
        if (XamlRoot is { IsHostVisible: false }) { _lastS = _clock.Elapsed.TotalSeconds; return; }
        double now = _clock.Elapsed.TotalSeconds;
        // 58 frames a second only while something needs it (traffic, the pointer, connecting, the connect burst); a calm connected picture (slow orbits and a breathing glow) is 20 frames: the owner's idle CPU measurement on 2026-11-29 showed 30 % of a core at 30 frames
        bool lively = IsLively(now); double interval = lively ? (_vm is { WindowActive: false } ? 1.0 / 10 : 1.0 / 30) : _state == "on" ? CalmInterval() : 1.0 / 30;
        if (now - _lastDraw < interval - 0.002) return; _lastDraw = now; long ft0 = System.Diagnostics.Stopwatch.GetTimestamp(); Frame(false); long ft = System.Diagnostics.Stopwatch.GetTimestamp() - ft0; lock (StatsGate) { _frameTicks += ft; if (ft > _worstTicks) _worstTicks = ft; if (lively) _livelyFrames++; }
        // a calm connected picture (no traffic, no pointer, no burst) leaves the display-synchronised drive for the slow timer
        if (_running && !lively && _state == "on" && now - _burstAt > BurstS + 0.1) ToTimer(CalmInterval());
    }
    static double TrafficLevel(double bps) { if (bps <= 0) return 0; double span = Math.Log10(LevelCap) - LevelFloor; double lp = (Math.Log10(1 + bps) - LevelFloor) / span, rp = Math.Sqrt(bps / LevelCap); return Math.Clamp(0.5 * Math.Max(0, lp) + 0.5 * rp, 0, 1); }
    // Every write in a frame goes through these: assigning the value a property already has still makes the framework redraw what depends on it (a gradient over a 370 x 170 ellipse every frame), so a write happens only when the value changes.
    static void SetC(SolidColorBrush b, Color c) { if (b.Color != c) b.Color = c; }
    static void SetC(GradientStop g, Color c) { if (g.Color != c) g.Color = c; }
    static void SetO(UIElement e, double v) { if (e.Opacity != v) e.Opacity = v; }
    static void SetV(UIElement e, Visibility v) { if (e.Visibility != v) e.Visibility = v; }
    static void SetT(Shape e, double v) { if (e.StrokeThickness != v) e.StrokeThickness = v; }
    void Frame(bool force)
    {
        if (_w < 50) return; Interlocked.Increment(ref FramesDrawn); double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(0.2, Math.Max(0, now - _lastS)); _lastS = now;
        _cur = Mix(_cur, _tgt, Math.Min(1, dt * 7)); bool settled = Math.Abs(_cur.R - _tgt.R) + Math.Abs(_cur.G - _tgt.G) + Math.Abs(_cur.B - _tgt.B) < 6; if (settled) _cur = _tgt;
        bool on = _state == "on", conn = _state is "connecting" or "stopping";
        double bps = on && _vm != null ? Math.Max(_vm.DownValue, _vm.UpValue) * 125_000 : 0; _level += (TrafficLevel(bps) - _level) * Math.Min(1, dt * 2.5);
        _lvDown += ((on && _vm != null ? TrafficLevel(_vm.DownValue * 125_000) : 0) - _lvDown) * Math.Min(1, dt * 3); _lvUp += ((on && _vm != null ? TrafficLevel(_vm.UpValue * 125_000) : 0) - _lvUp) * Math.Min(1, dt * 3);
        _phDown = (_phDown + dt * (0.07 + 0.55 * Math.Max(_level * 0.35, _lvDown))) % 1; _phUp = (_phUp + dt * (0.07 + 0.55 * Math.Max(_level * 0.35, _lvUp))) % 1;
        double load = Math.Clamp((_level - LoadFrom) / (1 - LoadFrom), 0, 1); SetC(_stateBrush, _cur); double cx = _w / 2, cy = SceneH / 2;
        // background glow
        SetC(_bgA, A(_cur, on || conn ? 50 : 20)); SetC(_bgB, A(_cur, on || conn ? 18 : 7)); SetC(_bgC, A(_cur, 0));
        // tunnel
        SetV(_dash, on ? Visibility.Collapsed : Visibility.Visible); { var vis = on ? Visibility.Visible : Visibility.Collapsed; SetV(_wide, vis); SetV(_core, vis); SetV(_hot, vis); }
        SetO(_dash, conn ? 0.55 : 0.4);
        if (on)
        {
            var hot = Mix(_cur, Color.FromArgb(255, 255, 255, 255), 0.35); var white = Color.FromArgb(255, 255, 255, 255); var core = load < 0.6 ? Mix(_cur, hot, load / 0.6) : Mix(hot, white, (load - 0.6) / 0.4 * 0.7);
            SetT(_wide, 12 + 18 * load); SetO(_wide, (34 + 70 * load) / 255); SetC(_hotBrush, hot); _hot.Stroke = _hotBrush; SetT(_hot, 6 + 8 * load); SetO(_hot, load > 0.05 ? 60 * load / 255 : 0);
            SetC(_coreBrush, core); _core.Stroke = _coreBrush; SetT(_core, 2.4 + 4.6 * load); SetO(_core, Math.Min(1, (150 + 100 * load) / 255));
        }
        // badges
        var ring = on ? Green : _mutedBrush.Color; SetC(_ringBrush, A(ring, on ? 170 : 90)); _badgeR.Stroke = _badgeL.Stroke = _ringBrush; SetC(_badgeFill, A(_textBrush.Color, 10)); _badgeL.Fill = _badgeR.Fill = _badgeFill;
        // particles along the tunnel: light STREAKS, not dots. Everything about them follows the traffic of their own direction, continuously: how many are lit, how fast they run, how long the tail is, how bright. A trickle is a few short sparks,
        // a download a dense river of long comets (the head leads, the tail fades; the head points where the data goes).
        double hide = D * 0.44; var sc = new Point(cx, cy);
        SetC(_dn0, A(_downBrush.Color, 240)); SetC(_dn1, A(_downBrush.Color, 0)); SetC(_up0, A(Green, 0)); SetC(_up1, A(Green, 240)); SetC(_partDown, _downBrush.Color); SetC(_partUp, Green);
        foreach (var (halo, dot, down, i, n, off) in _parts)
        {
            double lv = down ? _lvDown : _lvUp;
            if (!on || _samples.Length < 4 || lv <= 0.05) { SetO(halo, 0); SetO(dot, 0); continue; }   // the flow shows only while traffic flows
            double lit = n * Math.Clamp(lv * 1.1, 0, 1), weight = Math.Clamp(lit - i + 0.5, 0, 1); if (weight <= 0) { SetO(halo, 0); SetO(dot, 0); continue; }
            double t = ((down ? _phDown : _phUp) + off + (double)i / n) % 1; if (down) t = 1 - t;
            int idx = (int)Math.Clamp(Math.Round(t * (_samples.Length - 1)), 1, _samples.Length - 2); var p = _samples[idx]; var pa = _samples[idx - 1]; var pb = _samples[idx + 1];
            double angle = Math.Round(Math.Atan2(pb.Y - pa.Y, pb.X - pa.X) * 180 / Math.PI, 1);   // the direction of the path at this spot
            double fade = Math.Min(1, Math.Min(t * 8, (1 - t) * 8)) * weight; if (Math.Sqrt(Math.Pow(p.X - sc.X, 2) + Math.Pow(p.Y - sc.Y, 2)) < hide) fade *= 0.55;
            double len = 4 + 46 * Math.Pow(lv, 0.85), thick = 1.7 * (1 + 0.55 * lv), dy = down ? -3.2 : 3.2;
            halo.Fill = down ? _partDown : _partUp; SetO(halo, 55 * fade * Math.Min(1, lv * 1.5) / 255); Place(halo, p.X, p.Y + dy, 3 + 4.5 * lv);
            dot.Fill = down ? _streakDown : _streakUp; SetO(dot, fade); if (dot.RenderTransform is RotateTransform rt && rt.Angle != angle) rt.Angle = angle; Place(dot, p.X, p.Y + dy, len / 2, thick);
        }
        // probe while connecting
        for (int i = 0; i < _probe.Length; i++)
        {
            if (!conn || _samples.Length == 0) { SetO(_probe[i], 0); continue; }
            double t = (now / PulseS) % 1 - i * 0.018; if (t < 0) { SetO(_probe[i], 0); continue; } double fade = Math.Pow(1 - i / 10.0, 1.5); var p = _samples[(int)Math.Clamp(Math.Round(t * (_samples.Length - 1)), 0, _samples.Length - 1)];
            _probe[i].Fill = _stateBrush; SetO(_probe[i], 230 * fade / 255); Place(_probe[i], p.X, p.Y, 3.2 * (1 - i / 14.0));
        }
        // server pulse
        // the pulse ring has ONE size and is scaled by the compositor: resizing a shape every frame makes the app rasterise it again every frame
        if (on) { double ph = (now / (PulseS * 2)) % 1, rmax = BadgeR * 1.45; var rp = Right; PlaceFixed(_pulse, rp.X, rp.Y, rmax); double k = (1 + 0.45 * ph) / 1.45; var pv = ElementCompositionPreview.GetElementVisual(_pulse); pv.CenterPoint = new Vector3((float)rmax, (float)rmax, 0); pv.Scale = new Vector3((float)k, (float)k, 1); SetO(_pulse, 120 * (1 - ph) / 255); } else SetO(_pulse, 0);
        // connect burst
        double bp = (now - _burstAt) / BurstS;
        for (int k = 0; k < 2; k++)
        {
            if (bp < 0 || bp > 1) { SetO(_burst[k], 0); continue; }
            double ease = 1 - Math.Pow(1 - bp, 3), delay = k == 0 ? 0 : 0.18, local = Math.Clamp((ease - delay) / (1 - delay), 0, 1); if (local <= 0) { SetO(_burst[k], 0); continue; }
            double rad = D * 0.4 + local * _w * 0.32; SetC(_burstBrush, Green); _burst[k].Stroke = _burstBrush; _burst[k].StrokeThickness = k == 0 ? 3 : 1.6; SetO(_burst[k], 200 * (1 - local) / 255); Place(_burst[k], cx, cy, rad, Math.Min(rad * 0.62, SceneH / 2 - 2));
        }
        // orb: glow, track, ring, comet, satellites, disc, icon
        double breath = 0.5 + 0.5 * Math.Sin(2 * Math.PI * now / BreathS); double ga = on ? Math.Min(100, 55 + 45 * breath + 25 * _level) : conn ? 40 : 18;
        // the glow's gradient keeps its strongest alpha and the breathing is the element's OPACITY (compositor): a gradient that changes every frame is rasterised again every frame
        SetC(_ogA, A(_cur, 100)); SetC(_ogB, A(_cur, 0)); SetO(_orbGlow, ga / 100.0); SetO(_track, 55.0 / 255); SetO(_ring, on ? 1 : 0);
        SetV(_comet, conn ? Visibility.Visible : Visibility.Collapsed); if (conn) { _cometRot.Angle = 360 * ((now / SpinS) % 1); for (int i = 0; i < 6; i++) { _arcs[i].Stroke = _stateBrush; SetO(_arcs[i], Math.Pow(1 - i / 6.0, 1.6)); } }
        for (int i = 0; i < 3; i++)
        {
            if (!on) { SetO(_satHalo[i], 0); SetO(_satDot[i], 0); continue; }
            var (orbit, period, _, dotR) = Sats[i]; _satAng[i] += dt * 2 * Math.PI / period * (1 + 2.6 * _level);   // the orbits run faster with traffic; the angle is accumulated, so a change of speed is never a jump
            double ang = _satAng[i], x = cx + Math.Cos(ang) * R * orbit, y = cy + Math.Sin(ang) * R * orbit, dr = dotR * (1 + 0.45 * _level);
            _satHalo[i].Fill = _stateBrush; _satDot[i].Fill = _stateBrush; SetO(_satHalo[i], (60.0 + 80 * _level) / 255); SetO(_satDot[i], 1); Place(_satHalo[i], x, y, dr * 2.2); Place(_satDot[i], x, y, dr);
        }
        // ripples from the orb: with traffic the sphere sends rings across the card, more often and stronger the busier the line
        if (on && _level > LiveLevel) { _rippleAcc += dt * (0.12 + 0.9 * _level); if (_rippleAcc >= 1) { _rippleAcc = 0; int slot = Array.FindIndex(_rippleAt, t0 => now - t0 > 1.7); if (slot >= 0) _rippleAt[slot] = now; } } else _rippleAcc = 0;
        SetC(_rippleBrush, _cur);
        for (int k = 0; k < _ripple.Length; k++)
        {
            double age = (now - _rippleAt[k]) / 1.7; if (age < 0 || age > 1) { SetO(_ripple[k], 0); continue; }
            double e = 1 - Math.Pow(1 - age, 2.2), rad = D * 0.42 + e * (0.2 + 0.14 * _level) * _w; _ripple[k].Stroke = _rippleBrush; SetO(_ripple[k], (1 - age) * (0.10 + 0.32 * _level)); Place(_ripple[k], cx, cy, rad, Math.Min(rad * 0.62, SceneH / 2));
        }
        double disc = R * (_pressed ? 0.47 : 0.5); Place(_disc, cx, cy, disc); SetC(_discFill, A(_cur, _hover ? 60 : 34)); _disc.Fill = _discFill; SetO(_disc, 1); SetC(_discStroke, A(_cur, 150)); _disc.Stroke = _discStroke;
        var iconCol = _state == "off" ? _textBrush.Color : _cur; SetC(_iconBrush, iconCol); _iconArc.Stroke = _iconLine.Stroke = _iconBrush;
        if (!force && settled && _state == "off" && bp > 1 && !_hover && !_pressed) Stop();
    }
}
#endif
