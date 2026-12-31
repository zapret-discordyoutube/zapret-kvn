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

    // The button is the HUB of the gauge (owner 2026-12-01: it hung between the line and the gauge, "not in the middle and not all the way at the bottom"): the needle starts under it; the line above has its own gate marker where the wave turns from raw to locked.
    // Without the dial (Settings.SpeedDial, a user's wish 2026-12-25: only the numbers) the button comes up to the line and the picture is lower: no empty arc is left where the dial was.
    bool _dialOn = true; double SceneH => _dialOn ? 316 : 250; double BtnY => _dialOn ? 266 : 200;
    const double LineY = 104, BtnR = 36, DialR = 112, DialCy = 266, NodeHalf = 26, LevelCap = 125_000_000, LevelFloor = 2.0, BurstS = 0.9;
    const int DialTicks = 61, BtnTicks = 60, Cells = 20, WavePts = 110, MaxBeads = 14;
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    readonly Canvas _c = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    MainVM? _vm; string _state = "off"; double _lastS, _level, _phase, _burstAt = -10, _w, _lastDraw;
    bool _silent;   // connected, but the server answers nothing: the scene of a connection without its «ПОДКЛЮЧЕНО»
    bool _hover, _pressed, _running, _loaded, _timerMode; Microsoft.UI.Dispatching.DispatcherQueueTimer? _calmTimer;

    // pieces
    readonly Line _line = new(); readonly Polyline _waveRaw = new(), _waveLock = new(), _waveGlow = new();
    // The three point lists of the wave are made ONCE and refilled every frame: a new list per frame (three of them, 110 points each, about 980 frames a minute) left about 4 MB a minute of native memory waiting for the collector on the owner's PC (2026-12-01).
    readonly PointCollection _ptsRaw = new(), _ptsLock = new(), _ptsGlow = new(); bool _glowFilled; readonly Ellipse[] _beads = new Ellipse[MaxBeads]; readonly Ellipse _beadRing = new(); readonly Rectangle _gate = new() { Width = 3, Height = 34 }; readonly TextBlock _directLabel = new() { Text = "МИМО ТУННЕЛЯ", FontFamily = Mono, FontSize = 9, Opacity = 0 };
    readonly Rectangle _pcBox = new(), _pcFill = new(), _srvBox = new(); readonly Border _flagBox = new() { Width = 36, Height = 36, Visibility = Visibility.Collapsed }; readonly Image _flagImg = new() { Stretch = Stretch.UniformToFill }; readonly FontIcon _srvGlyph = new() { Glyph = "\uE774", FontSize = 20 };
    readonly TextBlock _capL = new() { Text = "ЭТОТ ПК", FontFamily = Mono, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextAlignment = TextAlignment.Center }, _capR = new() { Text = "СЕРВЕР", FontFamily = Mono, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _stateText = new() { FontFamily = Mono, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold }, _num = new() { FontSize = 54, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Text = "—" }, _unit = new() { FontFamily = Mono, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Text = "МБИТ/С ↓" }, _up = new() { FontFamily = Mono, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
    readonly Rectangle[] _cells = new Rectangle[Cells]; readonly Line[] _dial = new Line[DialTicks], _btn = new Line[BtnTicks]; readonly TextBlock[] _dialLabels = new TextBlock[SpeedFormat.DialMarks(SpeedFormat.Mbit).Count]; readonly Line _needle = new(); readonly Ellipse _pivot = new(), _ring = new(), _disc = new(), _focus = new();
    readonly Canvas _icon = new(); readonly WPath _iconArc = new(), _iconLine = new();
    // The button (disc, ring, ticks, icon, focus ring) sits in three nested canvases so the calm loop can move it as one piece: the outer one carries the perspective, the middle one the rock in the plane of the screen, the inner one the lean.
    readonly Canvas _hubHost = new(), _hubRock = new(), _hub = new(); Microsoft.UI.Dispatching.DispatcherQueueTimer? _idleTimer; double _idleAmount, _idleTarget, _idleLast; bool _idleOn; static readonly Windows.UI.ViewManagement.UISettings SysUi = new();
    /// Render runs only (`KVN_SHOT_IDLE_PHASE`, degrees): the loop is not started, the button is held at that point of the circle so a picture shows the lean (the render machine has no graphics card, where the loop is off by rule).
    static readonly bool ShotRun = Environment.GetEnvironmentVariable("KVN_SHOT_IDLE_PHASE") == "run";   // «run»: the real loop runs although the machine has no graphics card (to see that it moves; the rule itself is AnimationPolicy.IdleLoops)
    static readonly double? ShotPhase = double.TryParse(Environment.GetEnvironmentVariable("KVN_SHOT_IDLE_PHASE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sp) ? sp * Math.PI / 180 : null;
    readonly SolidColorBrush _beadEdge = new(), _amber = new(), _red = new(); readonly SolidColorBrush _ink = new(), _muted = new(), _blue = new(), _ice = new(), _faint = new(), _discFill = new(), _stroke = new();
    int _lastDialOn = -1, _lastBtnOn = -1, _lastCells = -1, _lastBtnHead = -1; double _lastNeedle = -999, _lastNum = -1, _lastUp = -1; string _lastStateText = "";
    Point _l, _r; Color _inkC, _mutedC, _blueC, _iceC;
    // the wave (`WaveField`), the ripples of the pointer and of the connect, and one bead per live connection
    double _x0, _x1, _wavePhase, _hoverAmp, _bandX, _ptrX = -1, _ptrY = -1, _lastRippleAt = -10; bool _inBand;
    readonly List<WaveField.Ripple> _ripples = new();
    IReadOnlyList<Kvn.Services.LiveFlow> _flows = Array.Empty<Kvn.Services.LiveFlow>(); readonly Dictionary<string, double> _beadS = new(); readonly List<(double X, double Y)> _beadXY = new(); readonly List<Kvn.Services.LiveFlow> _beadFlow = new(); int _tip = -1; string _tipId = "";
    void AddRipple(double x, double amp, double now) { _ripples.Add(new WaveField.Ripple(x, now, amp)); if (_ripples.Count > 12) _ripples.RemoveAt(0); _lastRippleAt = now; }
    /// The pointer is over the line (not over the button): the wave answers it.
    bool InBand(Point p) => _x1 > _x0 && p.X >= _x0 && p.X <= _x1 && Math.Abs(p.Y - LineY) < 64 && !InButton(p);

    public ConnectionScene()
    {
        Content = _c; Height = _c.Height = SceneH; IsTabStop = true; UseSystemFocusVisuals = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Кнопка подключения");
        _line.StrokeThickness = 1; _line.Stroke = _faint; _c.Children.Add(_line);
        // the wave and the live connections ride under everything else
        _waveGlow.Stroke = _blue; _waveGlow.StrokeThickness = 7; _waveGlow.Opacity = 0; _waveGlow.StrokeLineJoin = PenLineJoin.Round; _waveRaw.StrokeThickness = 2; _waveRaw.StrokeLineJoin = PenLineJoin.Round; _waveLock.StrokeThickness = 2.2; _waveLock.StrokeLineJoin = PenLineJoin.Round;
        _waveRaw.Points = _ptsRaw; _waveLock.Points = _ptsLock; _waveGlow.Points = _ptsGlow;
        foreach (var w in new UIElement[] { _waveGlow, _waveRaw, _waveLock }) { w.IsHitTestVisible = false; _c.Children.Add(w); }
        _gate.IsHitTestVisible = false; _gate.Fill = _muted; _c.Children.Add(_gate);   // where the traffic goes into the tunnel
        for (int i = 0; i < MaxBeads; i++) { _beads[i] = new Ellipse { Width = 6, Height = 6, Opacity = 0, IsHitTestVisible = false, Stroke = _beadEdge, StrokeThickness = 1.4 }; _c.Children.Add(_beads[i]); }
        _beadRing.Stroke = _ink; _beadRing.StrokeThickness = 1.4; _beadRing.Opacity = 0; _beadRing.IsHitTestVisible = false; _c.Children.Add(_beadRing); _directLabel.Foreground = _muted; _directLabel.IsHitTestVisible = false; _c.Children.Add(_directLabel);
        _pcBox.StrokeThickness = 2; _pcBox.Stroke = _ink; _pcBox.Width = _pcBox.Height = NodeHalf * 2; _pcFill.Fill = _ink; _pcFill.Width = _pcFill.Height = 28; _srvBox.StrokeThickness = 2; _srvBox.Stroke = _blue; _srvBox.Width = _srvBox.Height = NodeHalf * 2;
        foreach (var e in new UIElement[] { _pcBox, _pcFill, _srvBox }) _c.Children.Add(e);
        _flagBox.Child = _flagImg; _c.Children.Add(_flagBox); _srvGlyph.Foreground = _blue; _c.Children.Add(_srvGlyph); _c.Children.Add(_capL); _c.Children.Add(_capR);
        _capL.Foreground = _ink; _capR.Foreground = _ink; _stateText.Foreground = _muted; _num.Foreground = _ink; _unit.Foreground = _ink; _up.Foreground = _muted; foreach (var t in new[] { _stateText, _num, _unit, _up }) _c.Children.Add(t);
        for (int i = 0; i < Cells; i++) { _cells[i] = new Rectangle { Width = 5, Height = 8, Fill = _muted }; _c.Children.Add(_cells[i]); }
        for (int i = 0; i < DialTicks; i++) { _dial[i] = new Line { StrokeThickness = i % 10 == 0 ? 2 : 1.2, Stroke = _muted }; _c.Children.Add(_dial[i]); }
        for (int i = 0; i < _dialLabels.Length; i++) { _dialLabels[i] = new TextBlock { FontFamily = Mono, FontSize = 9, Foreground = _muted, Width = 48, TextAlignment = TextAlignment.Center }; _c.Children.Add(_dialLabels[i]); }
        _needle.StrokeThickness = 2.4; _needle.Stroke = _ink; _needle.StrokeStartLineCap = _needle.StrokeEndLineCap = PenLineCap.Round; _pivot.Width = _pivot.Height = 14; _pivot.Fill = _ink; _c.Children.Add(_needle); _c.Children.Add(_pivot);
        _ring.StrokeThickness = 2.5; _ring.Stroke = _ink; _disc.Fill = _discFill; _disc.Stroke = _stroke; _disc.StrokeThickness = 1.2; _c.Children.Add(_hubHost); _hubHost.Children.Add(_hubRock); _hubRock.Children.Add(_hub); _hub.Children.Add(_disc); _hub.Children.Add(_ring);
        for (int i = 0; i < BtnTicks; i++) { _btn[i] = new Line { StrokeThickness = i % 5 == 0 ? 1.8 : 1.2, Stroke = _muted }; _hub.Children.Add(_btn[i]); }
        foreach (var p in new[] { _iconArc, _iconLine }) { p.StrokeStartLineCap = p.StrokeEndLineCap = PenLineCap.Round; p.Stroke = _ink; _icon.Children.Add(p); } _hub.Children.Add(_icon);
        _focus.StrokeThickness = 2; _focus.StrokeDashArray = new DoubleCollection { 1, 2 }; _focus.Stroke = _ink; _focus.Visibility = Visibility.Collapsed; _hub.Children.Add(_focus);
        SizeChanged += (_, e) => Safely(() => Layout(e.NewSize.Width));
        Loaded += (_, _) => { _loaded = true; Safely(() => { Recolor(); Layout(ActualWidth); Kick(); ApplyIdle(); }); };
        Unloaded += (_, _) => { _loaded = false; Safely(() => { Stop(); ApplyIdle(); }); };
        ActualThemeChanged += (_, _) => Safely(() => { Recolor(); ResetCaches(); Kick(); });
        PointerMoved += OnMove; PointerPressed += OnDown; PointerReleased += OnUp; PointerExited += (_, _) => { _hover = false; _pressed = false; _inBand = false; _ptrX = -1; if (_tip >= 0) { _tip = -1; _tipId = ""; ToolTipService.SetToolTip(this, null); SetO(_beadRing, 0); } SetCursor(false); Kick(); };
        KeyDown += (_, e) => { if (e.Key is VirtualKey.Enter or VirtualKey.Space) { _vm?.ConnectCmd.Execute(null); e.Handled = true; } };
        GotFocus += (_, _) => { _focus.Visibility = FocusState == FocusState.Keyboard ? Visibility.Visible : Visibility.Collapsed; };
        LostFocus += (_, _) => _focus.Visibility = Visibility.Collapsed;
    }

    public void Attach(MainVM vm)
    {
        _vm = vm; vm.WindowVisibleChanged += () => Safely(() => { if (vm.WindowVisible) Kick(); else Stop(); ApplyIdle(); }); if (!vm.WindowVisible) Stop();
        vm.FlowsChanged += () => Safely(() => { _flows = vm.Flows; var alive = new HashSet<string>(_flows.Select(f => f.Id)); foreach (var k in _beadS.Keys.Where(k => !alive.Contains(k)).ToList()) _beadS.Remove(k); Kick(); }); _flows = vm.Flows;
        vm.Log("INFO", "ui", "Отрисовка: " + GpuInfo.Summary + (GpuInfo.Hardware ? " — спокойная картинка идёт на видеокарте" : " — без видеокарты картинка рисуется редко, чтобы не греть процессор"));
        vm.PropertyChanged += (_, e) => Safely(() =>
        {
            if (e.PropertyName is nameof(MainVM.StateKey) or nameof(MainVM.StateText)) SetWait(vm.StateText); if (e.PropertyName == nameof(MainVM.StateKey)) SetState(vm.StateKey); if (e.PropertyName == nameof(MainVM.CurrentName)) SetServer(vm.CurrentName); if (e.PropertyName == nameof(MainVM.CurrentCountry)) SetFlag(vm.CurrentCountry);
            if (e.PropertyName == nameof(MainVM.SpeedLook)) ApplyLook();
            if (e.PropertyName is nameof(MainVM.DownValue) or nameof(MainVM.UpValue) && !_running && _state == "on") Kick();
        });
        SetServer(vm.CurrentName); SetFlag(vm.CurrentCountry); _silent = vm.StateKey == "silent"; _state = _silent ? "on" : vm.StateKey; SetWait(vm.StateText); ApplyLook(); Kick();
    }
    /// The words of a wait are those of the window: it waits for the network or for the server. The picture stands still then, so a change of the words asks for one frame.
    string _waitText = "ЖДУ СЕТЬ…"; void SetWait(string text) { if (_state != "waiting" && _vm?.StateKey != "waiting") return; text = text.ToUpperInvariant(); if (text == _waitText) return; _waitText = text; Kick(); }
    int SpeedUnit => _vm?.Cfg.SpeedUnitIndex ?? SpeedFormat.Mbit;
    /// The two settings of the picture: the dial (with its cells) shown or not, and the unit of the numbers.
    void ApplyLook()
    {
        _dialOn = _vm?.Cfg.SpeedDial ?? true; Height = _c.Height = SceneH; var seen = _dialOn ? Visibility.Visible : Visibility.Collapsed;
        foreach (var e in _dial.Concat<UIElement>(_dialLabels).Concat(_cells).Append(_needle).Append(_pivot)) e.Visibility = seen;
        _unit.Text = SpeedFormat.Unit(SpeedUnit).ToUpperInvariant() + " ↓"; Layout(_w);
    }
    void SetServer(string name) => _capR.Text = string.IsNullOrWhiteSpace(name) ? "СЕРВЕР НЕ ВЫБРАН" : name.ToUpperInvariant();
    void SetFlag(string cc) { var img = Kvn.Ui.FlagImageConverter.For(cc); _flagImg.Source = img; _flagBox.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed; _srvGlyph.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible; }
    void SetState(string s)
    {
        bool silent = s == "silent"; if (silent) s = "on"; if (silent != _silent) { _silent = silent; Kick(); }
        if (s == _state) return;
        if (s == "on" && _state != "on") { _burstAt = _clock.Elapsed.TotalSeconds; AddRipple(_x0, 30, _burstAt); AddRipple(_w / 2, 16, _burstAt + 0.0); } else if (s != "on") _burstAt = -10;
        _state = s; Kick(); ApplyIdle();
    }

    // ---- colours: bone on dark, ink on light, one blue ----
    bool Dark => ActualTheme == ElementTheme.Dark;
    void Recolor()
    {
        _inkC = Dark ? Color.FromArgb(255, 236, 231, 221) : Color.FromArgb(255, 27, 27, 27); _mutedC = Dark ? Color.FromArgb(255, 96, 98, 108) : Color.FromArgb(255, 160, 162, 170);
        _blueC = Dark ? Color.FromArgb(255, 91, 108, 255) : Color.FromArgb(255, 50, 70, 220); _iceC = Dark ? Color.FromArgb(255, 150, 170, 255) : Color.FromArgb(255, 70, 90, 235);
        _waveGlow.StrokeThickness = Dark ? 7 : 4; _beadEdge.Color = Dark ? Color.FromArgb(255, 44, 44, 44) : Color.FromArgb(255, 255, 255, 255); _amber.Color = Dark ? Color.FromArgb(255, 255, 176, 32) : Color.FromArgb(255, 214, 112, 0);   /* a bead is a different colour from both halves of the wave (white/ice on white/blue was invisible on a real run, 2026-12-01) */   // a thin ring in the colour of the card keeps a bead readable on the wave
        _red.Color = Dark ? Color.FromArgb(255, 255, 99, 97) : Color.FromArgb(255, 200, 40, 45); _ink.Color = _inkC; _muted.Color = _mutedC; _blue.Color = _blueC; _ice.Color = _iceC; _faint.Color = Color.FromArgb(Dark ? (byte)70 : (byte)90, _inkC.R, _inkC.G, _inkC.B); _discFill.Color = Color.FromArgb(Dark ? (byte)120 : (byte)30, _inkC.R, _inkC.G, _inkC.B); _stroke.Color = Color.FromArgb(60, _inkC.R, _inkC.G, _inkC.B);
    }
    void ResetCaches() { _lastDialOn = _lastBtnOn = _lastCells = _lastBtnHead = -1; _lastNeedle = _lastNum = _lastUp = -999; _lastStateText = ""; }   // the numbers are written again too: their unit may have changed

    // ---- geometry ----
    readonly HashSet<FrameworkElement> _translated = new();
    /// An element is moved with its composition translation, not with Canvas.Left/Top (a layout property makes the canvas lay out again every frame).
    void Move(FrameworkElement e, double x, double y) { if (_translated.Add(e)) { ElementCompositionPreview.SetIsTranslationEnabled(e, true); Canvas.SetLeft(e, 0); Canvas.SetTop(e, 0); } e.Translation = new Vector3((float)x, (float)y, 0); }
    static double Level(double bps) { if (bps <= 0) return 0; double span = Math.Log10(LevelCap) - LevelFloor; double lp = (Math.Log10(1 + bps) - LevelFloor) / span, rp = Math.Sqrt(bps / LevelCap); return Math.Clamp(0.5 * Math.Max(0, lp) + 0.5 * rp, 0, 1); }
    /// The top of the big number: both sizes stand on one line.
    double NumTop => SceneH - 74 + (_num.FontSize < 54 ? 15 : 0);
    void Layout(double w)
    {
        if (w < 50) return; _w = w; double cx = w / 2; double side = Math.Max(64, Math.Min(w * 0.09, 110)); _l = new Point(side, LineY); _r = new Point(w - side, LineY);
        Move(_pcBox, _l.X - NodeHalf, LineY - NodeHalf); Move(_pcFill, _l.X - 14, LineY - 14); Move(_srvBox, _r.X - NodeHalf, LineY - NodeHalf); Move(_flagBox, _r.X - 18, LineY - 18); Move(_srvGlyph, _r.X - 10, LineY - 12);
        double cw = Math.Min(260, Math.Max(100, Math.Min(_l.X * 2 - 8, (w - _r.X) * 2 + 80))); _capL.Width = cw; _capR.Width = cw; Move(_capL, _l.X - cw / 2, LineY + NodeHalf + 10); Move(_capR, _r.X - cw / 2, LineY + NodeHalf + 10);
        double x0 = _l.X + 40, x1 = _r.X - 40; _x0 = x0; _x1 = x1; _line.X1 = x0; _line.X2 = x1; _line.Y1 = _line.Y2 = LineY; Move(_directLabel, x0, LineY + 40); Move(_gate, cx - 1.5, LineY - 17);
        Move(_stateText, 24, 14); Move(_num, 20, NumTop); Move(_unit, 24 + 8 + 0, SceneH - 84 + 2); Move(_up, 24 + 8 + 0, SceneH - 34);
        for (int i = 0; i < Cells; i++) Move(_cells[i], w - 24 - 160 + i * 8, 16);
        // the dial under the button
        for (int i = 0; i < DialTicks; i++) { double a = Math.PI + i * Math.PI / 60, len = i % 10 == 0 ? 14 : 6; var t = _dial[i]; t.X1 = cx + DialR * Math.Cos(a); t.Y1 = DialCy + DialR * Math.Sin(a); t.X2 = cx + (DialR - len) * Math.Cos(a); t.Y2 = DialCy + (DialR - len) * Math.Sin(a); }
        for (int k = 0; k < _dialLabels.Length; k++) { double mark = SpeedFormat.DialMarks(SpeedUnit)[k], a = Math.PI + Level(mark * 125_000) * Math.PI; _dialLabels[k].Text = SpeedFormat.DialMark(mark, SpeedUnit); Move(_dialLabels[k], cx + (DialR + 16) * Math.Cos(a) - 24, DialCy + (DialR + 16) * Math.Sin(a) - 7); }   // round speeds at the places where the needle really points for them
        Move(_pivot, cx - 7, DialCy - 7); _needle.X1 = cx; _needle.Y1 = DialCy;
        // the button
        Move(_disc, cx - (BtnR - 4), BtnY - (BtnR - 4)); _disc.Width = _disc.Height = (BtnR - 4) * 2; Move(_ring, cx - (BtnR - 4), BtnY - (BtnR - 4)); _ring.Width = _ring.Height = (BtnR - 4) * 2; Move(_focus, cx - BtnR - 12, BtnY - BtnR - 12); _focus.Width = _focus.Height = (BtnR + 12) * 2;
        for (int i = 0; i < BtnTicks; i++) { double a = Math.PI * 2 * i / BtnTicks - Math.PI / 2, len = i % 5 == 0 ? 9 : 4, ro = BtnR + 8; var t = _btn[i]; t.X1 = cx + ro * Math.Cos(a); t.Y1 = BtnY + ro * Math.Sin(a); t.X2 = cx + (ro - len) * Math.Cos(a); t.Y2 = BtnY + (ro - len) * Math.Sin(a); }
        LayoutIcon(); CenterHub(cx); ResetCaches(); Frame(true);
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
    void OnMove(object s, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(this).Position; bool h = InButton(p); if (h != _hover) { _hover = h; SetCursor(h); Kick(); }
        bool band = InBand(p); double now = _clock.Elapsed.TotalSeconds;
        if (band) { double dx = _ptrX < 0 ? 0 : Math.Abs(p.X - _ptrX); _hoverAmp = Math.Min(14, _hoverAmp + dx * 0.35); _bandX = p.X; if (dx > 3 && now - _lastRippleAt > 0.16) AddRipple(p.X, 4 + Math.Min(10, dx * 0.6), now); }
        _ptrX = p.X; _ptrY = p.Y; if (band != _inBand) _inBand = band; if (band || _hoverAmp > 0.05) Kick(); UpdateTip(p);
    }
    /// The bead under the pointer gets a ring and a tooltip: who opened the connection, where to, how fast, through the tunnel or past it.
    void UpdateTip(Point p)
    {
        int at = WaveField.Nearest(_beadXY, p.X, p.Y, 11);
        if (at == _tip && (at < 0 || _beadFlow[at].Id == _tipId)) return; _tip = at;
        if (at < 0) { _tipId = ""; ToolTipService.SetToolTip(this, null); SetO(_beadRing, 0); return; }
        var f = _beadFlow[at]; _tipId = f.Id; ToolTipService.SetToolTip(this, WaveField.Describe(f.Exe, f.Host, f.BytesPerSecond, f.Tunnel));
    }
    void OnDown(object s, PointerRoutedEventArgs e) { if (InBand(e.GetCurrentPoint(this).Position)) { AddRipple(e.GetCurrentPoint(this).Position.X, 26, _clock.Elapsed.TotalSeconds); Kick(); } if (InButton(e.GetCurrentPoint(this).Position)) { _pressed = true; CapturePointer(e.Pointer); Focus(FocusState.Pointer); LayoutIcon(); Kick(); } }
    void OnUp(object s, PointerRoutedEventArgs e) { bool was = _pressed; _pressed = false; ReleasePointerCapture(e.Pointer); LayoutIcon(); if (was && InButton(e.GetCurrentPoint(this).Position)) _vm?.ConnectCmd.Execute(null); Kick(); }

    // ---- the calm loop (AnimationPolicy.IdleLoops): the button leans towards a point that circles round it and rocks, in steps set from a timer ----
    bool SystemAnimations { get { try { return SysUi.AnimationsEnabled; } catch { return true; } } }
    /// The centre the three canvases turn about (the middle of the button) and the perspective of the outer one; set again whenever the width changes.
    void CenterHub(double cx)
    {
        if (Simple) return;
        var centre = new Vector3((float)cx, (float)BtnY, 0);
        ElementCompositionPreview.GetElementVisual(_hubRock).CenterPoint = centre; ElementCompositionPreview.GetElementVisual(_hub).CenterPoint = centre;
        var persp = Matrix4x4.Identity; persp.M34 = -1f / 220f;
        ElementCompositionPreview.GetElementVisual(_hubHost).TransformMatrix = Matrix4x4.CreateTranslation(-centre) * persp * Matrix4x4.CreateTranslation(centre);
    }
    void ApplyIdle()
    {
        if (Simple) return;
        bool want = ShotPhase is not null ? _loaded : AnimationPolicy.IdleLoops(Visible, _loaded, SystemAnimations, _state is "connecting" or "stopping", GpuInfo.Hardware || ShotRun);
        if (want == _idleOn) return; _idleOn = want; if (want) StartIdle(); else StopIdle();
    }
    /// The loop moves in STEPS from a timer of the window thread (`AnimationPolicy.IdleStepSeconds`), each step sets the three rotations once. An endless composition animation looked free but is not: the WinUI compositor runs in the
    /// app's process and draws every refresh of the monitor while any animation runs (owner's PC 2026-12-21, 170 Hz screen: its thread took 18 % of a core with the dashboard open behind other windows). Android steps its loop the same way (10 a second).
    void StartIdle()
    {
        _idleTarget = 1;
        if (ShotPhase is { } held) { _idleAmount = 1; IdlePose(held, 1); return; }
        RunIdleTimer();
    }
    void StopIdle()
    {
        _idleTarget = 0; if (ShotPhase is not null) return;
        if (_idleAmount > 0) RunIdleTimer();   // a short fade back to a flat button, then the timer stops: nothing ticks at rest
    }
    void RunIdleTimer()
    {
        if (DispatcherQueue is null) return;
        if (_idleTimer is null) { _idleTimer = DispatcherQueue.Timer(TimeSpan.FromSeconds(AnimationPolicy.IdleStepSeconds), true, _ => IdleStep()); }
        if (!_idleTimer.IsRunning) { _idleLast = _clock.Elapsed.TotalSeconds; _idleTimer.Start(); }
    }
    void IdleStep() => Safely(IdleStepCore);
    void IdleStepCore()
    {
        double now = _clock.Elapsed.TotalSeconds; _idleAmount = AnimationPolicy.IdleFade(_idleAmount, _idleTarget, now - _idleLast); _idleLast = now;
        IdlePose(AnimationPolicy.IdlePhase(now), _idleAmount);
        if (_idleAmount <= 0 && _idleTarget <= 0) _idleTimer?.Stop();
    }
    /// One pose: the face tips by the lean angle about an axis that turns with the phase, and the inner canvas rocks in the plane.
    void IdlePose(double phase, double amount)
    {
        var hub = ElementCompositionPreview.GetElementVisual(_hub);
        hub.RotationAxis = new Vector3((float)-Math.Sin(phase), (float)Math.Cos(phase), 0); hub.RotationAngleInDegrees = (float)(amount * AnimationPolicy.IdleTiltDegrees);
        ElementCompositionPreview.GetElementVisual(_hubRock).RotationAngleInDegrees = (float)AnimationPolicy.IdleRock(phase, amount);
    }

    // ---- the drive ----
    /// The window can be seen. When it cannot (hidden in the tray, minimized) no frame is scheduled at all; the window tells the view-model, which tells this control (`AnimationPolicy`).
    bool Visible => _vm is null || _vm.WindowVisible;
    /// An error while drawing never reaches the program: the first ones put the picture into the simple mode (one plain frame a second), the fifth stops it and takes its texts away, so no old state stays on the screen. The button works all the time.
    int _errors; const int MostErrors = 5; bool _broken; bool Simple => Anim.Off || _errors > 0;
    void Safely(Action draw)
    {
        if (_broken) return;
        try { draw(); }
        catch (Exception e)
        {
            _errors++; _broken = _errors >= MostErrors; Kvn.Services.Reports.AppErrors.NoteCrash(e, survived: true, window: true);
            Kvn.Domain.Tracing.Write("ERROR", "окно", $"ошибка картинки подключения ({_errors}), {(_broken ? "картинка остановлена" : "дальше простая")}: {e.GetType().Name} " + string.Join(" < ", Kvn.Services.Reports.AppErrors.FramesOf(e).Take(4)));
            try { Stop(); _idleTimer?.Stop(); if (_broken) foreach (var t in new UIElement[] { _stateText, _num, _unit, _up }) t.Visibility = Visibility.Collapsed; else Kick(); } catch (Exception) { }
        }
    }
    /// A simple start: one frame a second from a timer, never the compositor's frame callback.
    const double SimpleInterval = 1;
    void Kick() { if (_broken) return; if (Simple) { if (_loaded && !_running && Visible) { _running = true; _lastS = _clock.Elapsed.TotalSeconds; ToTimer(SimpleInterval); } return; } if (_timerMode) { StopTimer(); _running = false; } if (_loaded && !_running && Visible) { _running = true; _lastS = _clock.Elapsed.TotalSeconds; CompositionTarget.Rendering += OnFrame; } }
    void StopTimer() { _calmTimer?.Stop(); _timerMode = false; }
    void Stop() { if (_running) { CompositionTarget.Rendering -= OnFrame; _running = false; } StopTimer(); }
    void ToTimer(double interval)
    {
        if (!_running || _timerMode || DispatcherQueue is null) return;
        if (!Simple) CompositionTarget.Rendering -= OnFrame; _calmTimer ??= CreateCalmTimer(); _calmTimer.Interval = TimeSpan.FromSeconds(interval); _timerMode = true; _calmTimer.Start();
    }
    Microsoft.UI.Dispatching.DispatcherQueueTimer CreateCalmTimer() => DispatcherQueue.Timer(TimeSpan.FromSeconds(1), true, _ => OnCalmTick());
    bool IsLively(double now) => _level > LiveLevel || _pressed || _hover || _inBand || _hoverAmp > 0.15 || _ripples.Count > 0 || _state is "connecting" or "stopping" || now - _burstAt < BurstS + 0.1;
    double CalmInterval() => AnimationPolicy.Interval(AnimationPolicy.Drive.Calm, GpuInfo.Hardware);
    void OnCalmTick() => Safely(CalmTick);
    void CalmTick()
    {
        if (!_timerMode) return;
        double now = _clock.Elapsed.TotalSeconds; bool lively = IsLively(now); long ft0 = Stopwatch.GetTimestamp(); Frame(false); long ft = Stopwatch.GetTimestamp() - ft0; lock (StatsGate) { _frameTicks += ft; if (ft > _worstTicks) _worstTicks = ft; if (lively) _livelyFrames++; }
        if (!_running || Simple) return;
        if (lively || _state != "on") { StopTimer(); CompositionTarget.Rendering += OnFrame; _lastS = now; }
        else { double want = CalmInterval(); if (Math.Abs(_calmTimer!.Interval.TotalSeconds - want) > 0.001) _calmTimer.Interval = TimeSpan.FromSeconds(want); }
    }
    void OnFrame(object? s, object e) => Safely(NextFrame);
    void NextFrame()
    {
        double now = _clock.Elapsed.TotalSeconds; bool lively = IsLively(now); double interval = lively || _state != "on" ? AnimationPolicy.Interval(AnimationPolicy.Drive.Lively, GpuInfo.Hardware) : CalmInterval();
        if (now - _lastDraw < interval - 0.002) return; _lastDraw = now; long ft0 = Stopwatch.GetTimestamp(); Frame(false); long ft = Stopwatch.GetTimestamp() - ft0; lock (StatsGate) { _frameTicks += ft; if (ft > _worstTicks) _worstTicks = ft; if (lively) _livelyFrames++; }
        if (_running && !lively && _state == "on" && now - _burstAt > BurstS + 0.1) ToTimer(CalmInterval());
    }
    // every write goes through these: a value that did not change is not written (a write makes the framework draw again what depends on it)
    static void SetB(Shape s, Brush b) { if (!ReferenceEquals(s.Stroke, b)) s.Stroke = b; }
    static void SetF(Shape s, Brush b) { if (!ReferenceEquals(s.Fill, b)) s.Fill = b; }
    static void SetO(UIElement e, double v) { if (e.Opacity != v) e.Opacity = v; }
    static void SetText(TextBlock t, string s) { if (t.Text != s) t.Text = s; }

    /// One bead per live connection (the busiest, from the reading the app already takes every two seconds): it rides the wave from this PC toward the server, faster and bigger the more it moves; a connection that goes past the tunnel runs on its own lane below.
    void Beads(double now, double dt, double cx, bool on)
    {
        _beadXY.Clear(); _beadFlow.Clear(); bool anyDirect = false; int n = on ? Math.Min(_flows.Count, MaxBeads) : 0;
        for (int i = 0; i < MaxBeads; i++)
        {
            var b = _beads[i]; if (i >= n) { SetO(b, 0); continue; }
            var f = _flows[i]; double s0 = _beadS.TryGetValue(f.Id, out var sv) ? sv : WaveField.BeadStart(f.Id), s = (s0 + dt * WaveField.BeadSpeed(f.BytesPerSecond)) % 1.0; _beadS[f.Id] = s;
            double x = _x0 + (_x1 - _x0) * s, r = WaveField.BeadRadius(f.BytesPerSecond), y = f.Tunnel ? LineY + WaveField.Y(x, _x0, _x1, cx, _level, _wavePhase, now, _ripples) : LineY + 30;
            if (!f.Tunnel) anyDirect = true; if (Math.Abs(b.Width - r * 2) > 0.01) b.Width = b.Height = r * 2;
            Move(b, x - r, y - r); SetF(b, f.Tunnel ? _amber : _muted); SetO(b, f.BytesPerSecond > 0 ? 1 : 0.5); _beadXY.Add((x, y)); _beadFlow.Add(f);
        }
        if (_tip >= 0 && _tip < _beadXY.Count && _beadFlow[_tip].Id == _tipId) { var (bx, by) = _beadXY[_tip]; double rr = WaveField.BeadRadius(_beadFlow[_tip].BytesPerSecond) + 5; if (Math.Abs(_beadRing.Width - rr * 2) > 0.01) _beadRing.Width = _beadRing.Height = rr * 2; Move(_beadRing, bx - rr, by - rr); SetO(_beadRing, 1); } else SetO(_beadRing, 0);
        SetO(_directLabel, anyDirect ? 0.7 : 0);
    }

    void Frame(bool force)
    {
        if (_w < 50) return; Interlocked.Increment(ref FramesDrawn); double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(0.2, Math.Max(0, now - _lastS)); _lastS = now; double cx = _w / 2;
        bool on = _state == "on", conn = _state is "connecting" or "stopping", silent = on && _silent;   /* a silent server: this PC still lives, everything after the button is still and red */ double down = on && _vm != null ? _vm.DownValue : 0, upv = on && _vm != null ? _vm.UpValue : 0;
        double target = on ? Level(Math.Max(down, upv) * 125_000) : 0; _level += (target - _level) * Math.Min(1, dt * 3.0); if (Math.Abs(_level - target) < 0.002) _level = target;
        if (_dialOn)
        {
        // the needle: the live level, eased (never a jump)
        double ang = Math.PI + _level * Math.PI, nx = cx + (DialR - 8) * Math.Cos(ang), ny = DialCy + (DialR - 8) * Math.Sin(ang); double key = Math.Round(_level * 600);
        if (key != _lastNeedle) { _lastNeedle = key; _needle.X2 = nx; _needle.Y2 = ny; }
        // the dial and the cells light up to the level
        int dialOn = (int)Math.Round(_level * 60); if (dialOn != _lastDialOn) { for (int i = 0; i < DialTicks; i++) SetB(_dial[i], i <= dialOn && _level > 0.004 ? _blue : _muted); _lastDialOn = dialOn; }
        int cellsOn = (int)Math.Round(_level * Cells); if (cellsOn != _lastCells) { for (int i = 0; i < Cells; i++) SetF(_cells[i], i < cellsOn ? _blue : _muted); _lastCells = cellsOn; }
        }
        // the button: its ticks show the level, or a travelling light while connecting
        int head = conn ? (int)(now * 80) % BtnTicks : -1, btnOn = conn ? -2 : (int)Math.Round(_level * BtnTicks);
        if (btnOn != _lastBtnOn || head != _lastBtnHead) { for (int i = 0; i < BtnTicks; i++) SetB(_btn[i], conn ? (((i - head + BtnTicks) % BtnTicks) < 14 ? _blue : _muted) : (i < btnOn && _level > 0.004 ? _blue : _muted)); _lastBtnOn = btnOn; _lastBtnHead = head; }
        SetB(_ring, silent ? _red : on || conn ? _blue : _ink); _ring.StrokeThickness = _hover || _pressed ? 3.4 : 2.5; SetO(_disc, _hover ? 1 : 0.8);
        // the wave: ragged before the button, clean after it; the pointer and the connect add ripples; one bead per live connection rides it
        double x0 = _x0, x1 = _x1;
        if (x1 - x0 > 50)
        {
            _wavePhase += dt * (on ? 1.2 + 6.0 * _level : conn ? 3.0 : 0.6); _ripples.RemoveAll(r => now - r.At > WaveField.RippleLife); _hoverAmp *= Math.Exp(-dt * 3.2); if (_hoverAmp < 0.02) _hoverAmp = 0;
            double hAmp = _inBand ? Math.Max(_hoverAmp, 3.5) : _hoverAmp, hoverX = hAmp > 0 ? _bandX : double.NaN, lvl = on ? _level : 0;
            var raw = _ptsRaw; var lockp = _ptsLock; var glowp = _ptsGlow; raw.Clear(); lockp.Clear(); bool glowOn = on && _level > 0.12; if (glowOn || _glowFilled) glowp.Clear(); _glowFilled = glowOn; int cut = (int)Math.Round((cx - x0) / (x1 - x0) * WavePts);
            for (int i = 0; i <= WavePts; i++) { double x = x0 + (x1 - x0) * i / WavePts; var pt = new Point(x, LineY + WaveField.Y(x, x0, x1, cx, lvl, _wavePhase, now, _ripples, hoverX, hAmp)); if (i <= cut) raw.Add(pt); if (i >= cut) { if (silent) pt = new Point(x, LineY); lockp.Add(pt); if (glowOn) glowp.Add(pt); } }   // a collection has one owner: the glow gets its own copy
            /* the glow of a calm wave is invisible: its points are not filled */
            SetF(_gate, silent ? _red : on || conn ? _blue : _muted); SetB(_waveRaw, on ? _ink : _muted); SetB(_waveLock, silent ? _red : on || conn ? _ice : _muted); SetO(_waveGlow, on && !silent ? (0.18 + 0.4 * _level) * (Dark ? 1 : 0.4) : 0);   // on a light background the same glow is a fat tube: thinner and fainter
            Beads(now, dt, cx, on);
        }
        double bp = (now - _burstAt) / BurstS;
        // texts
        if (!ReferenceEquals(_stateText.Foreground, silent ? _red : _muted)) _stateText.Foreground = silent ? _red : _muted; string st = silent ? "СЕРВЕР НЕ ОТВЕЧАЕТ" : on ? "ПОДКЛЮЧЕНО" : conn ? (_state == "stopping" ? "ОТКЛЮЧЕНИЕ…" : "ПОДКЛЮЧЕНИЕ…") : _state == "waiting" ? _waitText : "ОТКЛЮЧЕНО"; if (st != _lastStateText) { _stateText.Text = st; _lastStateText = st; }
        // a reading that changed is written again however small it is: a threshold of 0.04 Mbit/s hid everything below 40 kbit/s
        if (on ? down != _lastNum : _lastNum != -2)
        {
            _lastNum = on ? down : -2; SetText(_num, on ? SpeedFormat.Number(down, SpeedUnit) : "—"); double size = _num.Text.Length > 5 ? 40 : 54; if (_num.FontSize != size) _num.FontSize = size;   // «943 000» in the big size would reach the dial
            Move(_num, 20, NumTop); double w = on ? 20 + size * SpeedFormat.WidthInEm(_num.Text) + 20 : 24 + 60; Move(_unit, w, SceneH - 52); Move(_up, w, SceneH - 34); }
        if (on ? upv != _lastUp : _lastUp != -2) { _lastUp = on ? upv : -2; SetText(_up, on ? $"{SpeedFormat.Number(upv, SpeedUnit)} ↑" : ""); }
        SetB(_pcBox, on ? _ink : _muted); SetF(_pcFill, on ? _ink : _muted); SetB(_srvBox, silent ? _red : on || conn ? _blue : _muted);
        var iconBrush = _ink; if (_iconArc.Stroke != iconBrush) { _iconArc.Stroke = iconBrush; _iconLine.Stroke = iconBrush; }
        if (!force && _state is "off" or "waiting" && bp > 1 && !_hover && !_pressed && !_inBand && _hoverAmp < 0.05 && _ripples.Count == 0 && _level < 0.002) Stop();
    }
}
#endif
