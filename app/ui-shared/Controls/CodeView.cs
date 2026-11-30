#if !WPF
using Kvn.Services.Editor;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI;
namespace Kvn.Ui.Controls;

/// Our own code editor (owner 2026-11-28: Monaco in a WebView lagged and froze). A monospace text area that draws only the lines in view, so a file of any length opens at once; every rule of editing lives in the tested `EditorModel`, the language
/// (colours, errors, completion with a description, hover) in an `IEditorLanguage`. This control draws and forwards keys and the mouse: caret, selection, current line, matching brackets, error underlines, line numbers, scroll bars,
/// find and replace (Ctrl+F, Ctrl+H), go to line (Ctrl+G), the completion list (typing or Ctrl+Space), a status line. Not yet: folding, minimap, input method composition.
public sealed class CodeView : Grid
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(CodeView), new PropertyMetadata("", (d, e) => ((CodeView)d).OnTextProperty((string)e.NewValue)));
    public static readonly DependencyProperty LanguageNameProperty = DependencyProperty.Register(nameof(LanguageName), typeof(string), typeof(CodeView), new PropertyMetadata("", (d, e) => ((CodeView)d).SetLanguage((string)e.NewValue)));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// "winws2" or "json".
    public string LanguageName { get => (string)GetValue(LanguageNameProperty); set => SetValue(LanguageNameProperty, value); }
    public EditorModel Model { get; private set; } = new();
    public event Action? TextChanged;
    /// Ctrl+S inside the editor.
    public event Action? SaveRequested;
    /// Screenshot runs: the editor that was created last, and a way to open the completion list without a key press.
    public static CodeView? Last { get; private set; }
    public void ShowCompletionNow() => ShowCompletion(explicitRequest: true);

    const double GutterWidth = 58, LineHeight = 20, FontSize_ = 13.5;
    readonly FontFamily _font = new("Cascadia Mono, Consolas");
    readonly Canvas _canvas = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) }, _gutter = new();
    readonly Canvas _overlay = new() { IsHitTestVisible = false };
    readonly ScrollBar _vbar = new() { Orientation = Orientation.Vertical, IndicatorMode = ScrollingIndicatorMode.MouseIndicator }, _hbar = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7, Margin = new Thickness(12, 4, 12, 4) }, _langLabel = new() { FontSize = 12, Opacity = 0.7, Margin = new Thickness(12, 4, 12, 4) };
    readonly List<TextBlock> _rows = new(), _numbers = new(); readonly List<Rectangle> _selRects = new(), _squiggles = new();
    readonly Rectangle _caret = new() { Width = 2 }, _lineHighlight = new(), _bracketA = new(), _bracketB = new();
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _blink, _diagTimer, _completeTimer;
    IEditorLanguage _language = Winws2Language.Instance; IReadOnlyList<Diagnostic> _diagnostics = Array.Empty<Diagnostic>();
    double _charWidth = 8, _top; double _left; bool _settingText, _dragging; int _visibleLines = 30; int _clicks; DateTime _lastClick;
    // find bar
    readonly Border _findBar = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 20, 0), CornerRadius = new CornerRadius(8), Padding = new Thickness(8) };
    readonly TextBox _findBox = new() { PlaceholderText = "Найти", Width = 220, MinHeight = 28 }, _replaceBox = new() { PlaceholderText = "Заменить на", Width = 220, MinHeight = 28, Visibility = Visibility.Collapsed };
    readonly ToggleButton _caseToggle = new() { Content = "Aa", MinWidth = 32, MinHeight = 28, Padding = new Thickness(6, 0, 6, 0) }, _wordToggle = new() { Content = "ab", MinWidth = 32, MinHeight = 28, Padding = new Thickness(6, 0, 6, 0) };
    readonly TextBlock _findCount = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0), FontSize = 12, MinWidth = 64 };
    // completion
    readonly Border _popup = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 230, MinWidth = 520, MaxWidth = 760, IsTabStop = false };
    Completion? _completion;
    TextBlock? _hover;

    public CodeView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(GutterWidth) }); ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        IsTabStop = true; UseSystemFocusVisuals = false; AllowFocusOnInteraction = true; CornerRadius = new CornerRadius(8);
        Background = new SolidColorBrush(Dark.Background);   // ApplyTheme sets the one of the real theme: an app-level resource is looked up in the app's theme, not the element's
        Children.Add(_gutter); SetColumn(_canvas, 1); Children.Add(_canvas); SetColumn(_overlay, 1); Children.Add(_overlay); SetColumn(_vbar, 2); Children.Add(_vbar);
        SetRow(_hbar, 1); SetColumn(_hbar, 1); Children.Add(_hbar);
        var bar = new Grid { Margin = new Thickness(0, 0, 0, 0) }; bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); bar.Children.Add(_status); SetColumn(_langLabel, 1); bar.Children.Add(_langLabel);
        SetRow(bar, 2); SetColumnSpan(bar, 3); Children.Add(bar);
        foreach (var surface in new[] { _canvas, _gutter, _overlay }) { var canvas = surface; canvas.SizeChanged += (_, e) => canvas.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) }; }   // a Canvas does not clip by itself in WinUI
        BuildFindBar(); SetColumn(_findBar, 1); Children.Add(_findBar); SetColumn(_popup, 1); Children.Add(_popup);
        _popup.Child = _list; _list.ItemTemplate = null; _list.DoubleTapped += (_, _) => AcceptCompletion();
        foreach (var r in new[] { _lineHighlight, _bracketA, _bracketB, _caret }) { r.IsHitTestVisible = false; _overlay.Children.Add(r); }
        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _blink = dq.CreateTimer(); _blink.Interval = TimeSpan.FromMilliseconds(530); _blink.Tick += (_, _) => { if (FocusState != FocusState.Unfocused) _caret.Opacity = _caret.Opacity > 0.5 ? 0 : 1; };
        _diagTimer = dq.CreateTimer(); _diagTimer.Interval = TimeSpan.FromMilliseconds(350); _diagTimer.IsRepeating = false; _diagTimer.Tick += (_, _) => { _diagnostics = _language.Diagnose(Model.Buffer); Render(); };
        _completeTimer = dq.CreateTimer(); _completeTimer.Interval = TimeSpan.FromMilliseconds(120); _completeTimer.IsRepeating = false; _completeTimer.Tick += (_, _) => ShowCompletion(explicitRequest: false);
        _vbar.Scroll += (_, e) => { _top = e.NewValue; Render(); }; _hbar.Scroll += (_, e) => { _left = e.NewValue; Render(); };
        Loaded += (_, _) => { MeasureChar(); ApplyTheme(); Layout(); _blink.Start(); }; Unloaded += (_, _) => _blink.Stop(); ActualThemeChanged += (_, _) => { ApplyTheme(); Render(); }; SizeChanged += (_, _) => Layout();
        GotFocus += (_, _) => { _caret.Opacity = 1; _blink.Start(); }; LostFocus += (_, _) => { if (!_findBar.IsPresent() && !_popup.IsPresent()) _caret.Opacity = 0; };
        KeyDown += OnKeyDown; CharacterReceived += OnChar; PointerPressed += OnPointerPressed; PointerMoved += OnPointerMoved; PointerReleased += (_, e) => { _dragging = false; ReleasePointerCapture(e.Pointer); }; PointerWheelChanged += OnWheel;
        SetModel(new EditorModel(Text)); SetLanguage(LanguageName); Last = this;
    }

    // ---------------- model and text
    void SetModel(EditorModel model)
    {
        Model = model; Model.CommentPrefix = _language.CommentPrefix; Model.Changed += OnModelChanged; _diagnostics = Array.Empty<Diagnostic>(); _top = 0; _left = 0; _diagTimer.Stop(); _diagTimer.Start(); Layout();
    }
    void OnTextProperty(string text) { if (_settingText) return; Model.Changed -= OnModelChanged; SetModel(new EditorModel(text ?? "")); }
    void OnModelChanged()
    {
        _settingText = true; try { var t = Model.Buffer.Text; if (Text != t) Text = t; } finally { _settingText = false; }
        TextChanged?.Invoke(); _diagTimer.Stop(); _diagTimer.Start(); EnsureCaretVisible(); Render();
    }
    void SetLanguage(string name)
    {
        _language = name switch { "json" => JsonLanguage.Instance, "singbox" => JsonSchemaLanguage.SingBox, "addresses" => AddressListLanguage.Instance, _ => Winws2Language.Instance }; Model.CommentPrefix = _language.CommentPrefix;
        _langLabel.Text = _language.Name switch { "json" => "JSON", "singbox" => "JSON · sing-box", "addresses" => "адреса и подсети", _ => "winws2" }; _diagnostics = _language.Diagnose(Model.Buffer); Render();
    }

    // ---------------- colours
    sealed record Palette(Color Text, Color Comment, Color Option, Color Value, Color Number, Color Path, Color Key, Color Keyword, Color Punct, Color Error, Color Selection, Color Line, Color Caret, Color Bracket, Color Gutter, Color GutterActive, Color Background);
    Palette _p = Dark;
    static readonly Palette Dark = new(C(0xD4D4D4), C(0x6A9955), C(0x9CDCFE), C(0xCE9178), C(0xB5CEA8), C(0x4EC9B0), C(0x9CDCFE), C(0x569CD6), C(0x8A8A8A), C(0xF44747), Color.FromArgb(90, 0x26, 0x4F, 0x78), Color.FromArgb(24, 255, 255, 255), C(0xFFFFFF), Color.FromArgb(90, 0x80, 0x80, 0x80), C(0x6E7681), C(0xC6C6C6), C(0x1C1C1C));
    static readonly Palette Light = new(C(0x1F1F1F), C(0x008000), C(0x001080), C(0xA31515), C(0x098658), C(0x267F99), C(0x0451A5), C(0x0000FF), C(0x777777), C(0xE51400), Color.FromArgb(80, 0xAD, 0xD6, 0xFF), Color.FromArgb(20, 0, 0, 0), C(0x000000), Color.FromArgb(70, 0x80, 0x80, 0x80), C(0x237893), C(0x0B216F), C(0xFFFFFF));
    static Color C(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    void ApplyTheme()
    {
        _p = ActualTheme == ElementTheme.Light ? Light : Dark; Background = new SolidColorBrush(_p.Background); _caret.Fill = new SolidColorBrush(_p.Caret); _lineHighlight.Fill = new SolidColorBrush(_p.Line); _bracketA.Fill = _bracketB.Fill = new SolidColorBrush(_p.Bracket);
        _findBar.Background = new SolidColorBrush(ActualTheme == ElementTheme.Light ? Color.FromArgb(255, 245, 245, 245) : Color.FromArgb(255, 48, 48, 48)); _popup.Background = new SolidColorBrush(ActualTheme == ElementTheme.Light ? Color.FromArgb(255, 250, 250, 250) : Color.FromArgb(255, 44, 44, 44));
    }
    Brush Brush_(TokenKind k) => new SolidColorBrush(k switch { TokenKind.Comment => _p.Comment, TokenKind.Option => _p.Option, TokenKind.Value => _p.Value, TokenKind.String => _p.Value, TokenKind.Number => _p.Number, TokenKind.Path => _p.Path, TokenKind.Key => _p.Key, TokenKind.Keyword => _p.Keyword, TokenKind.Punctuation or TokenKind.Operator => _p.Punct, TokenKind.Error => _p.Error, _ => _p.Text });

    // ---------------- layout and drawing
    void MeasureChar() { var t = new TextBlock { Text = new string('0', 100), FontFamily = _font, FontSize = FontSize_ }; t.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity)); _charWidth = Math.Max(5, t.DesiredSize.Width / 100); }
    void Layout()
    {
        if (ActualHeight < 40 || ActualWidth < 100) return;
        double h = _canvas.ActualHeight > 0 ? _canvas.ActualHeight : ActualHeight - 60; _visibleLines = Math.Max(3, (int)(h / LineHeight)); int rows = _visibleLines + 2;
        while (_rows.Count < rows) { var tb = new TextBlock { FontFamily = _font, FontSize = FontSize_, IsHitTestVisible = false }; _rows.Add(tb); _canvas.Children.Add(tb); var n = new TextBlock { FontFamily = _font, FontSize = FontSize_ - 1, TextAlignment = TextAlignment.Right, Width = GutterWidth - 14, IsHitTestVisible = false }; _numbers.Add(n); _gutter.Children.Add(n); }
        _vbar.Maximum = Math.Max(0, Model.Buffer.LineCount - 1); _vbar.ViewportSize = _visibleLines; _vbar.LargeChange = Math.Max(1, _visibleLines - 1); _vbar.SmallChange = 1;
        int longest = 0; for (int i = 0; i < Model.Buffer.LineCount && i < 20000; i++) longest = Math.Max(longest, Model.Buffer.Line(i).Length); double cols = Math.Max(0, (_canvas.ActualWidth - 24) / _charWidth); _hbar.Maximum = Math.Max(0, longest - cols + 4); _hbar.ViewportSize = cols; _hbar.Visibility = longest > cols ? Visibility.Visible : Visibility.Collapsed;
        Render();
    }
    int FirstLine => (int)Math.Clamp(Math.Floor(_top), 0, Math.Max(0, Model.Buffer.LineCount - 1));
    double X(int col) => 10 + col * _charWidth - _left * _charWidth; double Y(int line) => (line - FirstLine) * LineHeight;
    void Render()
    {
        if (_rows.Count == 0) return; var buffer = Model.Buffer; int first = FirstLine; _vbar.Value = first; _vbar.Maximum = Math.Max(0, buffer.LineCount - 1);
        for (int r = 0; r < _rows.Count; r++)
        {
            int line = first + r; var tb = _rows[r]; var num = _numbers[r];
            if (line >= buffer.LineCount || r > _visibleLines + 1) { tb.Visibility = num.Visibility = Visibility.Collapsed; continue; }
            tb.Visibility = num.Visibility = Visibility.Visible; Canvas.SetTop(tb, r * LineHeight); Canvas.SetLeft(tb, X(0)); Canvas.SetTop(num, r * LineHeight + 1); Canvas.SetLeft(num, 0);
            num.Text = (line + 1).ToString(); num.Foreground = new SolidColorBrush(line == Model.Caret.Line ? _p.GutterActive : _p.Gutter);
            var text = buffer.Line(line); tb.Inlines.Clear(); int at = 0;
            foreach (var t in _language.Tokenize(text)) { if (t.Start > at) AddRun(tb, text[at..t.Start], TokenKind.Plain); AddRun(tb, text.Substring(t.Start, t.Length), t.Kind); at = t.Start + t.Length; }
            if (at < text.Length) AddRun(tb, text[at..], TokenKind.Plain); if (text.Length == 0) tb.Inlines.Add(new Run { Text = " " });
        }
        DrawSelection(first); DrawDiagnostics(first); DrawCaret(first); UpdateStatus();
    }
    void AddRun(TextBlock tb, string s, TokenKind kind) => tb.Inlines.Add(new Run { Text = s, Foreground = Brush_(kind) });

    void DrawSelection(int first)
    {
        foreach (var r in _selRects) _overlay.Children.Remove(r); _selRects.Clear();
        if (!Model.HasSelection) return; var a = Model.SelStart; var b = Model.SelEnd;
        for (int l = Math.Max(a.Line, first); l <= Math.Min(b.Line, first + _visibleLines + 1); l++)
        {
            int c0 = l == a.Line ? a.Col : 0, c1 = l == b.Line ? b.Col : Model.Buffer.Line(l).Length + (l < b.Line ? 1 : 0); if (c1 <= c0 && l != b.Line) c1 = c0 + 1;
            var rect = new Rectangle { Width = Math.Max(3, (c1 - c0) * _charWidth), Height = LineHeight, Fill = new SolidColorBrush(_p.Selection), IsHitTestVisible = false }; Canvas.SetLeft(rect, X(c0)); Canvas.SetTop(rect, Y(l)); _overlay.Children.Insert(0, rect); _selRects.Add(rect);
        }
    }
    void DrawDiagnostics(int first)
    {
        foreach (var r in _squiggles) _overlay.Children.Remove(r); _squiggles.Clear();
        foreach (var d in _diagnostics) if (d.Line >= first && d.Line <= first + _visibleLines + 1)
        {
            var color = d.Severity == Severity.Error ? _p.Error : d.Severity == Severity.Warning ? Color.FromArgb(255, 0xCC, 0xA7, 0x00) : _p.Punct;
            var rect = new Rectangle { Width = Math.Max(4, (d.End - d.Start) * _charWidth), Height = 2, Fill = new SolidColorBrush(color), IsHitTestVisible = false }; Canvas.SetLeft(rect, X(d.Start)); Canvas.SetTop(rect, Y(d.Line) + LineHeight - 3); _overlay.Children.Add(rect); _squiggles.Add(rect);
        }
    }
    void DrawCaret(int first)
    {
        var c = Model.Caret; bool visible = c.Line >= first && c.Line <= first + _visibleLines + 1;
        _caret.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; _lineHighlight.Visibility = visible && !Model.HasSelection ? Visibility.Visible : Visibility.Collapsed; _caret.Opacity = 1;
        if (visible) { _caret.Height = LineHeight; Canvas.SetLeft(_caret, X(c.Col)); Canvas.SetTop(_caret, Y(c.Line)); _lineHighlight.Width = _canvas.ActualWidth; _lineHighlight.Height = LineHeight; Canvas.SetLeft(_lineHighlight, 0); Canvas.SetTop(_lineHighlight, Y(c.Line)); }
        foreach (var r in new[] { _bracketA, _bracketB }) r.Visibility = Visibility.Collapsed;
        if (visible && Model.MatchingBracket(c) is { } pair)
        {
            var from = Model.Buffer.Line(c.Line).Length > c.Col && "([{)]}".Contains(Model.Buffer.Line(c.Line)[c.Col]) ? c : new TextPos(c.Line, c.Col - 1); var spots = new[] { (_bracketA, from), (_bracketB, pair) };
            foreach (var (rect, p) in spots) if (p.Line >= first && p.Line <= first + _visibleLines + 1) { rect.Width = _charWidth; rect.Height = LineHeight; Canvas.SetLeft(rect, X(p.Col)); Canvas.SetTop(rect, Y(p.Line)); rect.Visibility = Visibility.Visible; }
        }
    }
    void UpdateStatus()
    {
        int errors = _diagnostics.Count(d => d.Severity == Severity.Error), warns = _diagnostics.Count(d => d.Severity == Severity.Warning); var here = _diagnostics.FirstOrDefault(d => d.Line == Model.Caret.Line && Model.Caret.Col >= d.Start && Model.Caret.Col <= d.End);
        _status.Text = $"Стр {Model.Caret.Line + 1}, кол {Model.Caret.Col + 1}" + (Model.HasSelection ? $" · выделено {Model.SelectedText.Length}" : "") + $" · всего строк: {Model.Buffer.LineCount}" + (errors + warns > 0 ? $" · ошибок {errors}, предупреждений {warns}" : "") + (here is null ? "" : "  ⚠ " + here.Message);
    }
    void EnsureCaretVisible()
    {
        int line = Model.Caret.Line; if (line < _top) _top = line; else if (line >= _top + _visibleLines - 1) _top = line - _visibleLines + 2; _top = Math.Clamp(_top, 0, Math.Max(0, Model.Buffer.LineCount - 1));
        double cols = (_canvas.ActualWidth - 24) / _charWidth; if (Model.Caret.Col < _left) _left = Math.Max(0, Model.Caret.Col - 4); else if (Model.Caret.Col > _left + cols - 2) _left = Model.Caret.Col - cols + 6; _left = Math.Max(0, _left);
        _vbar.Value = _top; _hbar.Value = _left; Layout();
    }

    // ---------------- keyboard
    static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
    async void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu);
        if (_popup.IsPresent()) { if (HandleCompletionKey(e.Key)) { e.Handled = true; return; } }
        if (e.OriginalSource is TextBox && (_findBar.IsPresent())) { if (e.Key == VirtualKey.Escape) { CloseFind(); e.Handled = true; } else if (e.Key == VirtualKey.Enter) { Model.FindNext(_findBox.Text, !shift, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true); UpdateFindCount(); e.Handled = true; } return; }
        e.Handled = true;
        switch (e.Key)
        {
            case VirtualKey.Left: if (ctrl) Model.WordLeft(shift); else Model.Left(shift); break;
            case VirtualKey.Right: if (ctrl) Model.WordRight(shift); else Model.Right(shift); break;
            case VirtualKey.Up: if (alt) Model.MoveLines(-1); else Model.Up(shift); break;
            case VirtualKey.Down: if (alt) Model.MoveLines(+1); else Model.Down(shift); break;
            case VirtualKey.Home: if (ctrl) Model.DocStart(shift); else Model.Home(shift); break;
            case VirtualKey.End: if (ctrl) Model.DocEnd(shift); else Model.End(shift); break;
            case VirtualKey.PageUp: Model.Up(shift, _visibleLines - 1); break;
            case VirtualKey.PageDown: Model.Down(shift, _visibleLines - 1); break;
            case VirtualKey.Enter: Model.Enter(); break;
            case VirtualKey.Back: if (ctrl) Model.DeleteWordBack(); else Model.Backspace(); break;
            case VirtualKey.Delete: Model.DeleteForward(); break;
            case VirtualKey.Tab: if (shift) Model.ShiftTab(); else Model.Tab(); break;
            case VirtualKey.Escape: CloseFind(); HidePopup(); break;
            case VirtualKey.Space when ctrl: ShowCompletion(explicitRequest: true); break;
            case VirtualKey.A when ctrl: Model.SelectAll(); break;
            case VirtualKey.Z when ctrl: if (shift) Model.Redo(); else Model.Undo(); break;
            case VirtualKey.Y when ctrl: Model.Redo(); break;
            case VirtualKey.C when ctrl: CopyToClipboard(Model.HasSelection ? Model.SelectedText : Model.Buffer.Line(Model.Caret.Line) + "\n"); break;
            case VirtualKey.X when ctrl: { var text = Model.HasSelection ? Model.Cut() : CutLine(); CopyToClipboard(text); break; }
            case VirtualKey.V when ctrl: try { var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent(); if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) Model.Paste(await content.GetTextAsync()); } catch (Exception) { } break;
            case VirtualKey.D when ctrl: Model.DuplicateLines(); break;
            case VirtualKey.K when ctrl && shift: Model.DeleteLines(); break;
            case (VirtualKey)191 when ctrl: Model.ToggleComment(); break;   // Ctrl+/
            case VirtualKey.S when ctrl: SaveRequested?.Invoke(); break;
            case VirtualKey.F when ctrl: OpenFind(replace: false); break;
            case VirtualKey.H when ctrl: OpenFind(replace: true); break;
            case VirtualKey.G when ctrl: GoToLine(); break;
            case VirtualKey.F3: Model.FindNext(_findBox.Text, !shift, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true); break;
            default: e.Handled = false; break;
        }
    }
    string CutLine() { var l = Model.Buffer.Line(Model.Caret.Line); Model.SelectLine(Model.Caret.Line); var t = Model.Cut(); return t.Length == 0 ? l + "\n" : t; }
    static void CopyToClipboard(string text) { var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage(); pkg.SetText(text); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg); }
    void OnChar(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (Down(VirtualKey.Control) && !Down(VirtualKey.Menu)) return; char c = e.Character; if (c < 32 || c == 127) return; if (_findBar.IsPresent() && FocusManager_IsText()) return;
        Model.Type(c.ToString()); e.Handled = true; if (char.IsLetterOrDigit(c) || c is '-' or '=' or '_' || (c is '"' or ':' && _language.Name == "singbox")) { _completeTimer.Stop(); _completeTimer.Start(); } else HidePopup();
    }
    static bool FocusManager_IsText() => Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement() is TextBox;

    // ---------------- mouse
    TextPos PosAt(Windows.Foundation.Point p) { int line = Math.Clamp(FirstLine + (int)(p.Y / LineHeight), 0, Model.Buffer.LineCount - 1); int col = (int)Math.Round((p.X - 10) / _charWidth + _left); return new TextPos(line, Math.Clamp(col, 0, Model.Buffer.Line(line).Length)); }
    void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer); var pt = e.GetCurrentPoint(_canvas); if (pt.Position.X < 0 || e.OriginalSource is TextBox) return; HidePopup();
        var pos = PosAt(pt.Position); bool shift = Down(VirtualKey.Shift); var now = DateTime.UtcNow; _clicks = (now - _lastClick).TotalMilliseconds < 450 ? _clicks + 1 : 1; _lastClick = now;
        if (_clicks == 2) Model.SelectWordAt(pos); else if (_clicks >= 3) Model.SelectLine(pos.Line); else Model.MoveTo(pos, shift);
        _dragging = true; CapturePointer(e.Pointer); e.Handled = true;
    }
    void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas); if (_dragging) { Model.MoveTo(PosAt(pt.Position), extend: true); return; }
        var pos = PosAt(pt.Position); var d = _diagnostics.FirstOrDefault(x => x.Line == pos.Line && pos.Col >= x.Start && pos.Col <= x.End); var tip = d?.Message ?? _language.Describe(Model.Buffer, pos); ToolTipService.SetToolTip(_canvas, tip);
    }
    void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta; if (Down(VirtualKey.Shift)) _left = Math.Clamp(_left - delta / 40.0, 0, _hbar.Maximum); else _top = Math.Clamp(_top - delta / 40.0, 0, Math.Max(0, Model.Buffer.LineCount - 1));
        _vbar.Value = _top; _hbar.Value = _left; Render(); e.Handled = true;
    }

    // ---------------- find, replace, go to line
    void BuildFindBar()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }; var prev = new Button { Content = "↑", MinWidth = 32, MinHeight = 28, Padding = new Thickness(6, 0, 6, 0) }; var next = new Button { Content = "↓", MinWidth = 32, MinHeight = 28, Padding = new Thickness(6, 0, 6, 0) }; var close = new Button { Content = "✕", MinWidth = 32, MinHeight = 28, Padding = new Thickness(6, 0, 6, 0) };
        row.Children.Add(_findBox); row.Children.Add(_caseToggle); row.Children.Add(_wordToggle); row.Children.Add(_findCount); row.Children.Add(prev); row.Children.Add(next); row.Children.Add(close);
        var replaceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }; var all = new Button { Content = "Заменить всё", MinHeight = 28, Padding = new Thickness(10, 0, 10, 0) }; var one = new Button { Content = "Заменить", MinHeight = 28, Padding = new Thickness(10, 0, 10, 0) };
        replaceRow.Children.Add(_replaceBox); replaceRow.Children.Add(one); replaceRow.Children.Add(all); replaceRow.SetBinding(VisibilityProperty, new Microsoft.UI.Xaml.Data.Binding { Source = _replaceBox, Path = new PropertyPath("Visibility") });
        _findBar.Child = new StackPanel { Spacing = 6, Children = { row, replaceRow } };
        _findBox.TextChanged += (_, _) => { if (Model.FindNext(_findBox.Text, true, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true)) { } UpdateFindCount(); };
        prev.Click += (_, _) => { Model.FindNext(_findBox.Text, false, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true); UpdateFindCount(); }; next.Click += (_, _) => { Model.FindNext(_findBox.Text, true, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true); UpdateFindCount(); }; close.Click += (_, _) => CloseFind();
        one.Click += (_, _) => { if (Model.HasSelection && string.Equals(Model.SelectedText, _findBox.Text, _caseToggle.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) Model.Replace(Model.SelStart, Model.SelEnd, _replaceBox.Text); Model.FindNext(_findBox.Text, true, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true); UpdateFindCount(); };
        all.Click += (_, _) => { int n = Model.ReplaceAll(_findBox.Text, _replaceBox.Text, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true); _findCount.Text = n + " замен"; };
        _caseToggle.Click += (_, _) => UpdateFindCount(); _wordToggle.Click += (_, _) => UpdateFindCount();
    }
    void OpenFind(bool replace) { if (Model.HasSelection && !Model.SelectedText.Contains('\n')) _findBox.Text = Model.SelectedText; _findBar.Visibility = Visibility.Visible; _replaceBox.Visibility = replace ? Visibility.Visible : Visibility.Collapsed; _findBox.Focus(FocusState.Keyboard); _findBox.SelectAll(); UpdateFindCount(); }
    void CloseFind() { if (!_findBar.IsPresent()) return; _findBar.Visibility = Visibility.Collapsed; Focus(FocusState.Programmatic); }
    void UpdateFindCount() { int n = Model.FindAll(_findBox.Text, _caseToggle.IsChecked == true, _wordToggle.IsChecked == true).Count; _findCount.Text = _findBox.Text.Length == 0 ? "" : n == 0 ? "нет" : n + " найдено"; }
    async void GoToLine()
    {
        var box = new TextBox { PlaceholderText = $"Номер строки (1–{Model.Buffer.LineCount})", MinWidth = 260 };
        var dlg = new ContentDialog { XamlRoot = XamlRoot, Title = "Перейти к строке", Content = box, PrimaryButtonText = "Перейти", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Primary, RequestedTheme = ActualTheme };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && int.TryParse(box.Text.Trim(), out var n)) Model.MoveTo(new TextPos(Math.Clamp(n - 1, 0, Model.Buffer.LineCount - 1), 0), false);
        Focus(FocusState.Programmatic);
    }

    // ---------------- completion
    void ShowCompletion(bool explicitRequest)
    {
        var c = _language.Complete(Model.Buffer, Model.Caret, explicitRequest); if (c is null || c.Items.Count == 0 || Model.HasSelection) { HidePopup(); return; }
        if (c.Items.Count == 1 && c.Items[0].InsertText == Model.Buffer.Slice(new TextPos(c.Line, c.Start), new TextPos(c.Line, c.End))) { HidePopup(); return; }
        _completion = c; _list.Items.Clear();
        foreach (var item in c.Items)
        {
            var row = new Grid { ColumnSpacing = 16, Height = 26 }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = item.Label, FontFamily = _font, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var detail = new TextBlock { Text = item.Detail, FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }; Grid.SetColumn(detail, 1); row.Children.Add(detail);
            _list.Items.Add(new ListViewItem { Content = row, Padding = new Thickness(8, 0, 8, 0), MinHeight = 0, Tag = item });
        }
        _list.SelectedIndex = 0; double x = X(c.Start), y = Y(Model.Caret.Line) + LineHeight + 2; if (y + 240 > _canvas.ActualHeight) y = Math.Max(0, Y(Model.Caret.Line) - 240);
        _popup.Margin = new Thickness(Math.Min(x, Math.Max(0, _canvas.ActualWidth - 560)), y, 0, 0); _popup.Visibility = Visibility.Visible;
    }
    void HidePopup() { _popup.Visibility = Visibility.Collapsed; _completion = null; }
    bool HandleCompletionKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Down: _list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1); _list.ScrollIntoView(_list.SelectedItem); return true;
            case VirtualKey.Up: _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1); _list.ScrollIntoView(_list.SelectedItem); return true;
            case VirtualKey.Enter: case VirtualKey.Tab: AcceptCompletion(); return true;
            case VirtualKey.Escape: HidePopup(); return true;
            default: return false;
        }
    }
    void AcceptCompletion()
    {
        if (_completion is not { } c || _list.SelectedItem is not ListViewItem { Tag: CompletionItem item }) { HidePopup(); return; }
        // a caret marker in the text says where the caret stops (inside `{}`, `[]`, `""`)
        int mark = item.InsertText.IndexOf(JsonSchemaLanguage.Caret); var insert = mark >= 0 ? item.InsertText.Remove(mark, 1) : item.InsertText;
        Model.Replace(new TextPos(c.Line, c.Start), new TextPos(c.Line, Math.Max(c.End, Model.Caret.Col)), insert); if (mark >= 0) Model.MoveTo(new TextPos(c.Line, c.Start + mark), false);
        HidePopup(); Focus(FocusState.Programmatic);
        if (item.InsertText.EndsWith('=') || item.Kind == "property") { _completeTimer.Stop(); _completeTimer.Start(); }
    }
}

static class CodeViewExt { public static bool IsPresent(this UIElement e) => e.Visibility == Visibility.Visible; }
#endif
