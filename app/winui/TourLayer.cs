using Kvn.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
namespace Spike;

/// The tour on screen: the page is dimmed, the target is lit through a hole in the dimming, and a card with the step sits next to it (or in the middle for the introduction). Arrows and Esc work; the dimming
/// takes the clicks, so nothing behind the tour is pressed by accident.
public sealed class TourLayer
{
    readonly Grid _layer = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Colors.Transparent) }; readonly XamlPath _dim = new() { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(150, 0, 0, 0))};
    readonly Border _frame = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(2), IsHitTestVisible = false, BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 76, 160, 255)) };
    readonly Canvas _canvas = new(); readonly Border _card = new() { Width = 400, Padding = new Thickness(20, 16, 20, 16), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
    readonly TextBlock _title = new() { FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, _body = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Opacity = 0.9 }, _count = new() { Opacity = 0.65, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _back = new() { Content = "Назад", Padding = new Thickness(14, 5, 14, 5) }, _next = new() { Padding = new Thickness(18, 5, 18, 5), Style = (Style)Application.Current.Resources["AccentButtonStyle"] }, _close = new() { Content = "Закрыть", Padding = new Thickness(14, 5, 14, 5) };
    readonly Grid _root; readonly TourVM _vm; readonly Func<string?, Task> _open; readonly Func<string?, Rect?> _locate; int _generation;

    public TourLayer(Grid root, TourVM vm, Func<string?, Task> open, Func<string?, Rect?> locate)
    {
        _root = root; _vm = vm; _open = open; _locate = locate;
        Recolor(); _root.ActualThemeChanged += (_, _) => Recolor();
        var buttons = new Grid { Margin = new Thickness(0, 16, 0, 0) }; buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; right.Children.Add(_close); right.Children.Add(_back); right.Children.Add(_next); Grid.SetColumn(right, 1); buttons.Children.Add(_count); buttons.Children.Add(right);
        var stack = new StackPanel(); stack.Children.Add(_title); stack.Children.Add(_body); stack.Children.Add(buttons); _card.Child = stack;
        _canvas.Children.Add(_dim); _canvas.Children.Add(_frame); _canvas.Children.Add(_card); _layer.Children.Add(_canvas); Grid.SetRowSpan(_layer, 2); root.Children.Add(_layer);
        _next.Click += (_, _) => _vm.Next(); _back.Click += (_, _) => _vm.Back(); _close.Click += (_, _) => _vm.Close();
        _layer.KeyDown += (_, e) => { if (e.Key is VirtualKey.Right or VirtualKey.Enter) { _vm.Next(); e.Handled = true; } else if (e.Key == VirtualKey.Left) { _vm.Back(); e.Handled = true; } else if (e.Key == VirtualKey.Escape) { _vm.Close(); e.Handled = true; } };
        _root.SizeChanged += (_, _) => { if (_vm.Active) _ = Render(); };
        _vm.Changed += () => _ = Render();
    }

    /// The card has its own colours for the theme of the window (the application resources follow the system theme, not the one the person chose).
    void Recolor()
    {
        bool dark = _root.ActualTheme == ElementTheme.Dark;
        _card.Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 43, 43, 43) : Windows.UI.Color.FromArgb(255, 252, 252, 252));
        _card.BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 70, 70, 70) : Windows.UI.Color.FromArgb(255, 205, 205, 205));
        _card.RequestedTheme = _root.ActualTheme;
    }

    async Task Render()
    {
        int generation = ++_generation; var step = _vm.Current;
        if (step is null) { _layer.Visibility = Visibility.Collapsed; return; }
        _title.Text = step.Title; _body.Text = step.Body; _count.Text = _vm.Counter; _next.Content = _vm.NextText; _back.Visibility = _vm.IsFirst ? Visibility.Collapsed : Visibility.Visible;
        _layer.Visibility = Visibility.Visible; _layer.Width = _root.ActualWidth; _layer.Height = _root.ActualHeight; _canvas.Width = _root.ActualWidth; _canvas.Height = _root.ActualHeight;
        if (!step.Hero) { await _open(step.Open); }
        Rect? target = null;
        if (!step.Hero) for (int attempt = 0; attempt < 8 && target is null && generation == _generation; attempt++) { await Task.Delay(attempt == 0 ? 320 : 120); target = _locate(step.Target); if (step.Target is null) break; }
        if (generation != _generation) return;
        Place(step, target); _next.Focus(FocusState.Programmatic);
    }

    Rect? _curLit; double _curX = double.NaN, _curY; Microsoft.UI.Dispatching.DispatcherQueueTimer? _tween;

    void Place(TourStep step, Rect? target)
    {
        double w = _root.ActualWidth, h = _root.ActualHeight; _card.Measure(new Size(_card.Width, h)); double cw = _card.Width, ch = _card.DesiredSize.Height; double x, y; Rect? lit = null;
        if (step.Hero || target is null || target.Value.Width < 2) { x = (w - cw) / 2; y = (h - ch) / 2; }
        else
        {
            var t = target.Value; var x0 = Math.Max(0, t.X - 6); var y0 = Math.Max(0, t.Y - 6); var r = new Rect(x0, y0, Math.Max(2, Math.Min(w - x0, t.Width + 12)), Math.Max(2, Math.Min(h - y0, t.Height + 12))); lit = r;
            // to the right of the target if there is room, else below, else above, else on top of the page's middle
            if (r.Right + 16 + cw <= w) { x = r.Right + 16; y = r.Y; }
            else if (r.Bottom + 16 + ch <= h) { x = r.X; y = r.Bottom + 16; }
            else if (r.Y - 16 - ch >= 0) { x = r.X; y = r.Y - 16 - ch; }
            else { x = (w - cw) / 2; y = (h - ch) / 2; }
        }
        x = Math.Max(12, Math.Min(x, w - cw - 12)); y = Math.Max(12, Math.Min(y, h - ch - 12)); Glide(lit, x, y);
    }

    /// Draws one frame: the dimmed page with a hole round the lit element, the blue frame on the hole and the card.
    void Apply(Rect? lit, double x, double y)
    {
        double w = _root.ActualWidth, h = _root.ActualHeight; var group = new GeometryGroup { FillRule = FillRule.EvenOdd }; group.Children.Add(new RectangleGeometry { Rect = new Rect(0, 0, w, h) });
        if (lit is { } l) { group.Children.Add(new RectangleGeometry { Rect = l }); _frame.Visibility = Visibility.Visible; Canvas.SetLeft(_frame, l.X); Canvas.SetTop(_frame, l.Y); _frame.Width = l.Width; _frame.Height = l.Height; }
        else _frame.Visibility = Visibility.Collapsed;
        Canvas.SetLeft(_card, x); Canvas.SetTop(_card, y); _dim.Data = group;
    }

    /// From one step to the next the blue frame and the card slide (ease-out, 380 ms) instead of jumping; the first step and a change to or from a step without a target appear at once.
    void Glide(Rect? lit, double x, double y)
    {
        _tween?.Stop(); var from = _curLit; double fx = _curX, fy = _curY; bool known = !double.IsNaN(fx); _curLit = lit; _curX = x; _curY = y;
        if (!known) { Apply(lit, x, y); return; }
        var start = Environment.TickCount64; const int ms = 380;
        _tween = _card.DispatcherQueue.CreateTimer(); _tween.Interval = TimeSpan.FromMilliseconds(15);
        _tween.Tick += (timer, _) =>
        {
            double p = Math.Min(1, (Environment.TickCount64 - start) / (double)ms), e = 1 - Math.Pow(1 - p, 3);
            Rect? now = lit; if (from is { } f && lit is { } t) now = new Rect(f.X + (t.X - f.X) * e, f.Y + (t.Y - f.Y) * e, f.Width + (t.Width - f.Width) * e, f.Height + (t.Height - f.Height) * e);
            Apply(now, fx + (x - fx) * e, fy + (y - fy) * e); if (p >= 1) timer.Stop();
        };
        _tween.Start();
    }
}
