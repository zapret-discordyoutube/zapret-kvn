#if !WPF
using System.Diagnostics;
using Kvn.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using WPath = Microsoft.UI.Xaml.Shapes.Path;
using System.Numerics;
namespace Kvn.Ui.Controls;

/// The dashboard scene, «Циферблат» (owner's choice of 2026-12-01 among five brutal concepts, `docs/concepts/scenes-brutal`): this PC, a ruled line with chevrons to the server, the button in the middle and a dial under it whose needle is the live speed.
/// Plain traffic is the colour of the text before the button, locked traffic is blue after it. Everything that moves follows the REAL traffic: the number of chevrons and their speed, the lit cells of the dial and the button, the needle and the big number.
/// Time based; the frame callback unsubscribes itself at rest (the drive is the one of the earlier scene: display-synchronised frames while something moves, a slow timer when calm).
public sealed class ConnectionScene : UserControl
{
    /// Traffic level (0..1, a log scale) from which the picture counts as busy: about 100 kB/s. Below it the picture is calm.
    const double LiveLevel = 0.25;
    public static long FramesDrawn;
    static long _frameTicks, _worstTicks, _livelyFrames; static readonly object StatsGate = new();
    public static string? TakeFrameSummary(long framesBefore, out long framesNow)
    {
        framesNow = Interlocked.Read(ref FramesDrawn); long n = framesNow - framesBefore, ticks, worst, lively; lock (StatsGate) { ticks = _frameTicks; worst = _worstTicks; lively = _livelyFrames; _frameTicks = _worstTicks = _livelyFrames = 0; }
        if (n <= 0) return null; double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return $"рисование картинки подключения: {n} кадров за минуту (из них «живых», при трафике или наведении: {lively}), в среднем {ticks * f / n:0.##} мс на кадр, самый долгий {worst * f:0.#} мс, всего {ticks * f:0} мс = {ticks * f / 600:0.#} % одного ядра";
    }

    const double SceneH = 290, LineY = 104, BtnY = 136, BtnR = 36, DialR = 112, DialCy = 252, NodeHalf = 26, LevelCap = 125_000_000, LevelFloor = 2.0, BurstS = 0.9;
    const int DialTicks = 61, BtnTicks = 60, Cells = 20, MaxChevrons = 16;
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    readonly Canvas _c = new() { Height = SceneH };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    MainVM? _vm; string _state = "off"; double _lastS, _level, _phase, _burstAt = -10, _w, _lastDraw;
    bool _hover, _pressed, _running, _loaded, _timerMode; Microsoft.UI.Dispatching.DispatcherQueueTimer? _calmTimer;

    // pieces
    readonly Line _line = new(); readonly WPath _ruler = new();
    readonly Rectangle _pcBox = new(), _pcFill = new(), _srvBox = new(), _sweep = new(); readonly Border _flagBox = new() { Width = 36, Height = 36, Visibility = Visibility.Collapsed }; readonly Image _flagImg = new() { Stretch = Stretch.UniformToFill }; readonly FontIcon _srvGlyph = new() { Glyph = "\uE774", FontSize = 20 };
    readonly TextBlock _capL = new() { Text = "ЭТОТ ПК", FontFamily = Mono, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextAlignment = TextAlignment.Center }, _capR = new() { Text = "СЕРВЕР", FontFamily = Mono, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _stateText = new() { FontFamily = Mono, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold }, _num = new() { FontSize = 54, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Text = "—" }, _unit = new() { FontFamily = Mono, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Text = "МБИТ/С ↓" }, _up = new() { FontFamily = Mono, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
    readonly Rectangle[] _cells = new Rectangle[Cells]; readonly Line[] _dial = new Line[DialTicks], _btn = new Line[BtnTicks]; static readonly double[] LabelMbit = { 0, 1, 10, 50, 100, 250, 500, 1000 }; readonly TextBlock[] _dialLabels = new TextBlock[LabelMbit.Length]; readonly Line _needle = new(); readonly Ellipse _pivot = new(), _ring = new(), _disc = new(), _focus = new();
    readonly Canvas _icon = new(); readonly WPath _iconArc = new(), _iconLine = new(); readonly Polygon[] _chev = new Polygon[MaxChevrons];
    readonly SolidColorBrush _ink = new(), _muted = new(), _blue = new(), _ice = new(), _faint = new(), _discFill = new(), _stroke = new();
    int _lastDialOn = -1, _lastBtnOn = -1, _lastCells = -1, _lastBtnHead = -1; double _lastNeedle = -999, _lastNum = -1, _lastUp = -1; string _lastStateText = "";
    Point _l, _r; Color _inkC, _mutedC, _blueC, _iceC;

    public ConnectionScene()
    {
        Content = _c; Height = SceneH; IsTabStop = true; UseSystemFocusVisuals = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Кнопка подключения");
        _line.StrokeThickness = 1; _line.Stroke = _faint; _c.Children.Add(_line); _ruler.Stroke = _faint; _ruler.StrokeThickness = 1; _c.Children.Add(_ruler);
        _pcBox.StrokeThickness = 2; _pcBox.Stroke = _ink; _pcBox.Width = _pcBox.Height = NodeHalf * 2; _pcFill.Fill = _ink; _pcFill.Width = _pcFill.Height = 28; _srvBox.StrokeThickness = 2; _srvBox.Stroke = _blue; _srvBox.Width = _srvBox.Height = NodeHalf * 2;
        foreach (var e in new UIElement[] { _pcBox, _pcFill, _srvBox }) _c.Children.Add(e);
        _flagBox.Child = _flagImg; _c.Children.Add(_flagBox); _srvGlyph.Foreground = _blue; _c.Children.Add(_srvGlyph); _c.Children.Add(_capL); _c.Children.Add(_capR);
        _capL.Foreground = _ink; _capR.Foreground = _ink; _stateText.Foreground = _muted; _num.Foreground = _ink; _unit.Foreground = _ink; _up.Foreground = _muted; foreach (var t in new[] { _stateText, _num, _unit, _up }) _c.Children.Add(t);
        for (int i = 0; i < Cells; i++) { _cells[i] = new Rectangle { Width = 5, Height = 8, Fill = _muted }; _c.Children.Add(_cells[i]); }
        for (int i = 0; i < DialTicks; i++) { _dial[i] = new Line { StrokeThickness = i % 10 == 0 ? 2 : 1.2, Stroke = _muted }; _c.Children.Add(_dial[i]); }
        for (int i = 0; i < _dialLabels.Length; i++) { _dialLabels[i] = new TextBlock { FontFamily = Mono, FontSize = 9, Foreground = _muted, Width = 34, TextAlignment = TextAlignment.Center }; _c.Children.Add(_dialLabels[i]); }
        _needle.StrokeThickness = 2.4; _needle.Stroke = _ink; _needle.StrokeStartLineCap = _needle.StrokeEndLineCap = PenLineCap.Round; _pivot.Width = _pivot.Height = 14; _pivot.Fill = _ink; _c.Children.Add(_needle); _c.Children.Add(_pivot);
        _ring.StrokeThickness = 2.5; _ring.Stroke = _ink; _disc.Fill = _discFill; _disc.Stroke = _stroke; _disc.StrokeThickness = 1.2; _c.Children.Add(_disc); _c.Children.Add(_ring);
        for (int i = 0; i < BtnTicks; i++) { _btn[i] = new Line { StrokeThickness = i % 5 == 0 ? 1.8 : 1.2, Stroke = _muted }; _c.Children.Add(_btn[i]); }
        foreach (var p in new[] { _iconArc, _iconLine }) { p.StrokeStartLineCap = p.StrokeEndLineCap = PenLineCap.Round; p.Stroke = _ink; _icon.Children.Add(p); } _c.Children.Add(_icon);
        for (int i = 0; i < MaxChevrons; i++) { _chev[i] = new Polygon { Points = { new Point(-9, -9), new Point(2, 0), new Point(-9, 9), new Point(-4, 0) }, Fill = _ink, Opacity = 0 }; _c.Children.Add(_chev[i]); }
        _sweep.Width = 2; _sweep.Height = 70; _sweep.Fill = _blue; _sweep.Opacity = 0; _c.Children.Add(_sweep);
        _focus.StrokeThickness = 2; _focus.StrokeDashArray = new DoubleCollection { 1, 2 }; _focus.Stroke = _ink; _focus.Visibility = Visibility.Collapsed; _c.Children.Add(_focus);
        SizeChanged += (_, e) => Layout(e.NewSize.Width);
        Loaded += (_, _) => { _loaded = true; Recolor(); Layout(ActualWidth); Kick(); };
        Unloaded += (_, _) => { _loaded = false; Stop(); };
        ActualThemeChanged += (_, _) => { Recolor(); ResetCaches(); Kick(); };
        PointerMoved += OnMove; PointerPressed += OnDown; PointerReleased += OnUp; PointerExited += (_, _) => { _hover = false; _pressed = false; SetCursor(false); Kick(); };
        KeyDown += (_, e) => { if (e.Key is VirtualKey.Enter or VirtualKey.Space) { _vm?.ConnectCmd.Execute(null); e.Handled = true; } };
        GotFocus += (_, _) => { _focus.Visibility = FocusState == FocusState.Keyboard ? Visibility.Visible : Visibility.Collapsed; };
        LostFocus += (_, _) => _focus.Visibility = Visibility.Collapsed;
    }

    public void Attach(MainVM vm)
    {
        _vm = vm; vm.Log("INFO", "ui", "Отрисовка: " + GpuInfo.Summary + (GpuInfo.Hardware ? " — спокойная картинка идёт на видеокарте" : " — без видеокарты картинка рисуется редко, чтобы не греть процессор"));
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainVM.StateKey)) SetState(vm.StateKey); if (e.PropertyName == nameof(MainVM.CurrentName)) SetServer(vm.CurrentName); if (e.PropertyName == nameof(MainVM.CurrentCountry)) SetFlag(vm.CurrentCountry);
            if (e.PropertyName is nameof(MainVM.DownValue) or nameof(MainVM.UpValue) && !_running && _state == "on") Kick();
        };
        SetServer(vm.CurrentName); SetFlag(vm.CurrentCountry); _state = vm.StateKey; Kick();
    }
    void SetServer(string name) => _capR.Text = string.IsNullOrWhiteSpace(name) ? "СЕРВЕР НЕ ВЫБРАН" : name.ToUpperInvariant();
    void SetFlag(string cc) { var img = Kvn.Ui.FlagImageConverter.For(cc); _flagImg.Source = img; _flagBox.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed; _srvGlyph.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible; }
    void SetState(string s)
    {
        if (s == _state) return;
        if (s == "on" && _state != "on") _burstAt = _clock.Elapsed.TotalSeconds; else if (s != "on") _burstAt = -10;
        _state = s; Kick();
    }

    // ---- colours: bone on dark, ink on light, one blue ----
    bool Dark => ActualTheme == ElementTheme.Dark;
    void Recolor()
    {
        _inkC = Dark ? Color.FromArgb(255, 236, 231, 221) : Color.FromArgb(255, 27, 27, 27); _mutedC = Dark ? Color.FromArgb(255, 96, 98, 108) : Color.FromArgb(255, 160, 162, 170);
        _blueC = Dark ? Color.FromArgb(255, 91, 108, 255) : Color.FromArgb(255, 50, 70, 220); _iceC = Dark ? Color.FromArgb(255, 150, 170, 255) : Color.FromArgb(255, 70, 90, 235);
        _ink.Color = _inkC; _muted.Color = _mutedC; _blue.Color = _blueC; _ice.Color = _iceC; _faint.Color = Color.FromArgb(Dark ? (byte)70 : (byte)90, _inkC.R, _inkC.G, _inkC.B); _discFill.Color = Color.FromArgb(Dark ? (byte)120 : (byte)30, _inkC.R, _inkC.G, _inkC.B); _stroke.Color = Color.FromArgb(60, _inkC.R, _inkC.G, _inkC.B);
    }
    void ResetCaches() { _lastDialOn = _lastBtnOn = _lastCells = _lastBtnHead = -1; _lastNeedle = _lastNum = _lastUp = -999; _lastStateText = ""; }

    // ---- geometry ----
    readonly HashSet<FrameworkElement> _translated = new();
    /// An element is moved with its composition translation, not with Canvas.Left/Top (a layout property makes the canvas lay out again every frame).
    void Move(FrameworkElement e, double x, double y) { if (_translated.Add(e)) { ElementCompositionPreview.SetIsTranslationEnabled(e, true); Canvas.SetLeft(e, 0); Canvas.SetTop(e, 0); } e.Translation = new Vector3((float)x, (float)y, 0); }
    static double Level(double bps) { if (bps <= 0) return 0; double span = Math.Log10(LevelCap) - LevelFloor; double lp = (Math.Log10(1 + bps) - LevelFloor) / span, rp = Math.Sqrt(bps / LevelCap); return Math.Clamp(0.5 * Math.Max(0, lp) + 0.5 * rp, 0, 1); }
    static string Pretty(double mbit) => mbit < 0.05 ? "0" : mbit < 10 ? mbit.ToString("0.#") : Math.Round(mbit).ToString("0");
    void Layout(double w)
    {
        if (w < 50) return; _w = w; double cx = w / 2; double side = Math.Max(64, Math.Min(w * 0.09, 110)); _l = new Point(side, LineY); _r = new Point(w - side, LineY);
        Move(_pcBox, _l.X - NodeHalf, LineY - NodeHalf); Move(_pcFill, _l.X - 14, LineY - 14); Move(_srvBox, _r.X - NodeHalf, LineY - NodeHalf); Move(_flagBox, _r.X - 18, LineY - 18); Move(_srvGlyph, _r.X - 10, LineY - 12);
        double cw = Math.Min(260, Math.Max(100, Math.Min(_l.X * 2 - 8, (w - _r.X) * 2 + 80))); _capL.Width = cw; _capR.Width = cw; Move(_capL, _l.X - cw / 2, LineY + NodeHalf + 10); Move(_capR, _r.X - cw / 2, LineY + NodeHalf + 10);
        double x0 = _l.X + 40, x1 = _r.X - 40; _line.X1 = x0; _line.X2 = x1; _line.Y1 = _line.Y2 = LineY; var g = new GeometryGroup();
        for (int k = 0; k <= 180; k++) { double x = x0 + (x1 - x0) * k / 180, len = k % 10 == 0 ? 8 : 3; g.Children.Add(new LineGeometry { StartPoint = new Point(x, LineY + 16), EndPoint = new Point(x, LineY + 16 + len) }); } _ruler.Data = g;
        Move(_stateText, 24, 14); Move(_num, 20, SceneH - 74); Move(_unit, 24 + 8 + 0, SceneH - 84 + 2); Move(_up, 24 + 8 + 0, SceneH - 34);
        for (int i = 0; i < Cells; i++) Move(_cells[i], w - 24 - 160 + i * 8, 16);
        // the dial under the button
        for (int i = 0; i < DialTicks; i++) { double a = Math.PI + i * Math.PI / 60, len = i % 10 == 0 ? 14 : 6; var t = _dial[i]; t.X1 = cx + DialR * Math.Cos(a); t.Y1 = DialCy + DialR * Math.Sin(a); t.X2 = cx + (DialR - len) * Math.Cos(a); t.Y2 = DialCy + (DialR - len) * Math.Sin(a); }
        for (int k = 0; k < _dialLabels.Length; k++) { double a = Math.PI + Level(LabelMbit[k] * 125_000) * Math.PI; _dialLabels[k].Text = Pretty(LabelMbit[k]); Move(_dialLabels[k], cx + (DialR + 16) * Math.Cos(a) - 17, DialCy + (DialR + 16) * Math.Sin(a) - 7); }   // round speeds at the places where the needle really points for them
        Move(_pivot, cx - 7, DialCy - 7); _needle.X1 = cx; _needle.Y1 = DialCy;
        // the button
        Move(_disc, cx - (BtnR - 4), BtnY - (BtnR - 4)); _disc.Width = _disc.Height = (BtnR - 4) * 2; Move(_ring, cx - (BtnR - 4), BtnY - (BtnR - 4)); _ring.Width = _ring.Height = (BtnR - 4) * 2; Move(_focus, cx - BtnR - 12, BtnY - BtnR - 12); _focus.Width = _focus.Height = (BtnR + 12) * 2;
        for (int i = 0; i < BtnTicks; i++) { double a = Math.PI * 2 * i / BtnTicks - Math.PI / 2, len = i % 5 == 0 ? 9 : 4, ro = BtnR + 8; var t = _btn[i]; t.X1 = cx + ro * Math.Cos(a); t.Y1 = BtnY + ro * Math.Sin(a); t.X2 = cx + (ro - len) * Math.Cos(a); t.Y2 = BtnY + (ro - len) * Math.Sin(a); }
        LayoutIcon(); ResetCaches(); Frame(true);
    }
    void LayoutIcon()
    {
        double r = _pressed ? 11.5 : 13; Canvas.SetLeft(_icon, _w / 2); Canvas.SetTop(_icon, BtnY + 2);
        var f = new PathFigure { StartPoint = new Point(-0.5 * r, -0.866 * r) }; f.Segments.Add(new ArcSegment { Point = new Point(0.5 * r, -0.866 * r), Size = new Size(r, r), SweepDirection = SweepDirection.Counterclockwise, IsLargeArc = true });
        var g = new PathGeometry(); g.Figures.Add(f); _iconArc.Data = g; _iconArc.StrokeThickness = _iconLine.StrokeThickness = 3;
        var f2 = new PathFigure { StartPoint = new Point(0, -r * 1.3) }; f2.Segments.Add(new LineSegment { Point = new Point(0, -r * 0.1) }); var g2 = new PathGeometry(); g2.Figures.Add(f2); _iconLine.Data = g2;
    }

    // ---- input ----
    bool InButton(Point p) => Math.Sqrt(Math.Pow(p.X - _w / 2, 2) + Math.Pow(p.Y - BtnY, 2)) <= BtnR + 8;
    void SetCursor(bool hand) => ProtectedCursor = InputSystemCursor.Create(hand ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);
    void OnMove(object s, PointerRoutedEventArgs e) { bool h = InButton(e.GetCurrentPoint(this).Position); if (h != _hover) { _hover = h; SetCursor(h); Kick(); } }
    void OnDown(object s, PointerRoutedEventArgs e) { if (InButton(e.GetCurrentPoint(this).Position)) { _pressed = true; CapturePointer(e.Pointer); Focus(FocusState.Pointer); LayoutIcon(); Kick(); } }
    void OnUp(object s, PointerRoutedEventArgs e) { bool was = _pressed; _pressed = false; ReleasePointerCapture(e.Pointer); LayoutIcon(); if (was && InButton(e.GetCurrentPoint(this).Position)) _vm?.ConnectCmd.Execute(null); Kick(); }

    // ---- the drive ----
    void Kick() { if (_timerMode) { StopTimer(); _running = false; } if (_loaded && !_running) { _running = true; _lastS = _clock.Elapsed.TotalSeconds; CompositionTarget.Rendering += OnFrame; } }
    void StopTimer() { _calmTimer?.Stop(); _timerMode = false; }
    void Stop() { if (_running) { CompositionTarget.Rendering -= OnFrame; _running = false; } StopTimer(); }
    void ToTimer(double interval)
    {
        if (!_running || _timerMode || DispatcherQueue is null) return;
        CompositionTarget.Rendering -= OnFrame; _calmTimer ??= CreateCalmTimer(); _calmTimer.Interval = TimeSpan.FromSeconds(interval); _timerMode = true; _calmTimer.Start();
    }
    Microsoft.UI.Dispatching.DispatcherQueueTimer CreateCalmTimer() { var t = DispatcherQueue.CreateTimer(); t.IsRepeating = true; t.Tick += (_, _) => OnCalmTick(); return t; }
    bool IsLively(double now) => _level > LiveLevel || _pressed || _hover || _state is "connecting" or "stopping" || now - _burstAt < BurstS + 0.1;
    double CalmInterval() => _vm is { WindowActive: false } ? 1.0 / 5 : 1.0 / (GpuInfo.Hardware ? 20 : 6);
    void OnCalmTick()
    {
        if (!_timerMode) return; if (XamlRoot is { IsHostVisible: false }) { _lastS = _clock.Elapsed.TotalSeconds; return; }
        double now = _clock.Elapsed.TotalSeconds; bool lively = IsLively(now); long ft0 = Stopwatch.GetTimestamp(); Frame(false); long ft = Stopwatch.GetTimestamp() - ft0; lock (StatsGate) { _frameTicks += ft; if (ft > _worstTicks) _worstTicks = ft; if (lively) _livelyFrames++; }
        if (!_running) return;
        if (lively || _state != "on") { StopTimer(); CompositionTarget.Rendering += OnFrame; _lastS = now; }
        else { double want = CalmInterval(); if (Math.Abs(_calmTimer!.Interval.TotalSeconds - want) > 0.001) _calmTimer.Interval = TimeSpan.FromSeconds(want); }
    }
    void OnFrame(object? s, object e)
    {
        if (XamlRoot is { IsHostVisible: false }) { _lastS = _clock.Elapsed.TotalSeconds; return; }
        double now = _clock.Elapsed.TotalSeconds; bool lively = IsLively(now); double interval = lively ? (_vm is { WindowActive: false } ? 1.0 / 10 : 1.0 / 30) : _state == "on" ? CalmInterval() : 1.0 / 30;
        if (now - _lastDraw < interval - 0.002) return; _lastDraw = now; long ft0 = Stopwatch.GetTimestamp(); Frame(false); long ft = Stopwatch.GetTimestamp() - ft0; lock (StatsGate) { _frameTicks += ft; if (ft > _worstTicks) _worstTicks = ft; if (lively) _livelyFrames++; }
        if (_running && !lively && _state == "on" && now - _burstAt > BurstS + 0.1) ToTimer(CalmInterval());
    }
    // every write goes through these: a value that did not change is not written (a write makes the framework draw again what depends on it)
    static void SetB(Shape s, Brush b) { if (!ReferenceEquals(s.Stroke, b)) s.Stroke = b; }
    static void SetF(Shape s, Brush b) { if (!ReferenceEquals(s.Fill, b)) s.Fill = b; }
    static void SetO(UIElement e, double v) { if (e.Opacity != v) e.Opacity = v; }
    static void SetText(TextBlock t, string s) { if (t.Text != s) t.Text = s; }

    void Frame(bool force)
    {
        if (_w < 50) return; Interlocked.Increment(ref FramesDrawn); double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(0.2, Math.Max(0, now - _lastS)); _lastS = now; double cx = _w / 2;
        bool on = _state == "on", conn = _state is "connecting" or "stopping"; double down = on && _vm != null ? _vm.DownValue : 0, upv = on && _vm != null ? _vm.UpValue : 0;
        double target = on ? Level(Math.Max(down, upv) * 125_000) : 0; _level += (target - _level) * Math.Min(1, dt * 3.0); if (Math.Abs(_level - target) < 0.002) _level = target;
        // the needle: the live level, eased (never a jump)
        double ang = Math.PI + _level * Math.PI, nx = cx + (DialR - 8) * Math.Cos(ang), ny = DialCy + (DialR - 8) * Math.Sin(ang); double key = Math.Round(_level * 600);
        if (key != _lastNeedle) { _lastNeedle = key; _needle.X2 = nx; _needle.Y2 = ny; }
        // the dial and the cells light up to the level
        int dialOn = (int)Math.Round(_level * 60); if (dialOn != _lastDialOn) { for (int i = 0; i < DialTicks; i++) SetB(_dial[i], i <= dialOn && _level > 0.004 ? _blue : _muted); _lastDialOn = dialOn; }
        int cellsOn = (int)Math.Round(_level * Cells); if (cellsOn != _lastCells) { for (int i = 0; i < Cells; i++) SetF(_cells[i], i < cellsOn ? _blue : _muted); _lastCells = cellsOn; }
        // the button: its ticks show the level, or a travelling light while connecting
        int head = conn ? (int)(now * 80) % BtnTicks : -1, btnOn = conn ? -2 : (int)Math.Round(_level * BtnTicks);
        if (btnOn != _lastBtnOn || head != _lastBtnHead) { for (int i = 0; i < BtnTicks; i++) SetB(_btn[i], conn ? (((i - head + BtnTicks) % BtnTicks) < 14 ? _blue : _muted) : (i < btnOn && _level > 0.004 ? _blue : _muted)); _lastBtnOn = btnOn; _lastBtnHead = head; }
        SetB(_ring, on || conn ? _blue : _ink); _ring.StrokeThickness = _hover || _pressed ? 3.4 : 2.5; SetO(_disc, _hover ? 1 : 0.8);
        // chevrons along the ruled line: how many and how fast follow the traffic (before the button the colour of the text, after it blue)
        _phase = (_phase + dt * (on ? 0.05 + 0.55 * _level : conn ? 0.25 : 0)) % 1; int n = on ? 3 + (int)(10 * _level) : conn ? 3 : 0; double x0 = _l.X + 40, x1 = _r.X - 40;
        for (int i = 0; i < MaxChevrons; i++)
        {
            var ch = _chev[i]; if (i >= n) { SetO(ch, 0); continue; }
            double t = (_phase + (double)i / Math.Max(1, n)) % 1, x = x0 + (x1 - x0) * t; Move(ch, x, LineY); SetF(ch, x > cx || conn ? _ice : _ink); SetO(ch, Math.Min(1, Math.Min(t * 12, (1 - t) * 12)) * (conn ? 0.7 : 1));
        }
        // the connect sweep: one blue bar from this PC to the server
        double bp = (now - _burstAt) / BurstS; if (bp >= 0 && bp <= 1) { double e = 1 - Math.Pow(1 - bp, 3); Move(_sweep, x0 + (x1 - x0) * e, LineY - 35); SetO(_sweep, 1 - bp); } else SetO(_sweep, 0);
        // texts
        string st = on ? "ПОДКЛЮЧЕНО" : conn ? (_state == "stopping" ? "ОТКЛЮЧЕНИЕ…" : "ПОДКЛЮЧЕНИЕ…") : "ОТКЛЮЧЕНО"; if (st != _lastStateText) { _stateText.Text = st; _lastStateText = st; }
        if (Math.Abs(down - _lastNum) > 0.04 || (!on && _lastNum != -2)) { _lastNum = on ? down : -2; SetText(_num, on ? $"{down:0.0}" : "—"); double w = on ? 24 + _num.Text.Length * 31 : 24 + 60; Move(_unit, w, SceneH - 52); Move(_up, w, SceneH - 34); }
        if (Math.Abs(upv - _lastUp) > 0.04 || (!on && _lastUp != -2)) { _lastUp = on ? upv : -2; SetText(_up, on ? $"{upv:0.0} ↑" : ""); }
        SetB(_pcBox, on ? _ink : _muted); SetF(_pcFill, on ? _ink : _muted); SetB(_srvBox, on || conn ? _blue : _muted);
        var iconBrush = _ink; if (_iconArc.Stroke != iconBrush) { _iconArc.Stroke = iconBrush; _iconLine.Stroke = iconBrush; }
        if (!force && _state == "off" && bp > 1 && !_hover && !_pressed && _level < 0.002) Stop();
    }
}
#endif
