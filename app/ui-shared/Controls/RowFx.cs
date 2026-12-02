using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Controls; using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Controls;

/// The motion of a server row when its state changes (`ServerItem.RowState`: "" / "target" while connecting / "current" once connected). The row is a Grid that holds two tagged children:
/// `wash` (the tint, fades in and out) and `underline` (a thin line: it sweeps along the row while the server is being connected to, draws across when it is connected and fades away).
/// A row that is only being shown (scrolled into view, recycled for another server) gets its final look at once: only a live change of THE SAME server is animated.
public static class RowFx
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(string), typeof(RowFx), new PropertyMetadata("", OnState));
    public static string GetState(DependencyObject o) => (string)o.GetValue(StateProperty);
    public static void SetState(DependencyObject o, string v) => o.SetValue(StateProperty, v);
    /// The real progress of the connection attempt of the server in this row (0..1): the underline is that long, it only grows during the attempt.
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.RegisterAttached("Progress", typeof(double), typeof(RowFx), new PropertyMetadata(0.0, OnProgress));
    public static double GetProgress(DependencyObject o) => (double)o.GetValue(ProgressProperty);
    public static void SetProgress(DependencyObject o, double v) => o.SetValue(ProgressProperty, v);
    static void OnProgress(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Grid row || GetState(row) != "target" || Part(row, "underline") is not Border line || line.RenderTransform is not ScaleTransform scale) return;
        double to = Math.Clamp((double)e.NewValue, 0.03, 1); if (to > scale.ScaleX) Anim.Run(scale, "ScaleX", scale.ScaleX, to, 420);
    }
    static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached("Owner", typeof(object), typeof(RowFx), new PropertyMetadata(null));

    static readonly DependencyProperty FitHookedProperty = DependencyProperty.RegisterAttached("FitHooked", typeof(bool), typeof(RowFx), new PropertyMetadata(false));
    /// The tint, the line and the bar reach the WHOLE width of the list item, edge to edge and square: the row's content is inset by the item's padding (16) and by the group indent, and the tint used to stop at that inset with rounded ends.
    static void Fit(Grid row)
    {
        double left = -row.Margin.Left, right = -row.Margin.Right;   // the row grid sits inside the plate by its own margin: the tint reaches the plate's edges
        if (Part(row, "wash") is { } wash) wash.Margin = new Thickness(left, 0, right, 0);
        if (Part(row, "underline") is { } line) line.Margin = new Thickness(left, 0, right, 0);
        if (Part(row, "bar") is { } bar) bar.Margin = new Thickness(left, 0, 0, 0);
        if (!(bool)row.GetValue(FitHookedProperty)) { row.SetValue(FitHookedProperty, true); row.RegisterPropertyChangedCallback(FrameworkElement.MarginProperty, (_, _) => Fit(row)); }
    }
    static FrameworkElement? Part(Grid g, string tag) { foreach (var c in g.Children) if (c is FrameworkElement f && (f.Tag as string) == tag) return f; return null; }

    /// The tint, the line and the bar are created when a row first gets a state (a connection starts): almost no row ever has one, and three more elements in every row of a big list cost time on every rebuild (measured 2026-11-30).
    static void EnsureParts(Grid row)
    {
        if (Part(row, "wash") is not null) return; int span = Math.Max(1, row.ColumnDefinitions.Count);
        var wash = new Border { Tag = "wash", CornerRadius = new CornerRadius(0), Opacity = 0, IsHitTestVisible = false };
        var line = new Border { Tag = "underline", Height = 2, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(0), Opacity = 0, IsHitTestVisible = false };
        var bar = new Border { Tag = "bar", Width = 4, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(0), IsHitTestVisible = false };
        foreach (var part in new[] { wash, line, bar }) Grid.SetColumnSpan(part, span);
        row.Children.Insert(0, wash); row.Children.Insert(1, line); row.Children.Insert(2, bar);
    }

    static void OnState(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Grid row) return;
        if (string.IsNullOrEmpty(e.NewValue as string) && Part(row, "wash") is null) return;   // no state and never had one: nothing to draw or clear
        EnsureParts(row); if (Part(row, "wash") is not Border wash || Part(row, "underline") is not Border line) return;
        Fit(row); if (Part(row, "bar") is Border bar) bar.Background = new RowBarBrushConverter().Conv(e.NewValue as string ?? "", null) as Brush; var state = (string)e.NewValue; var server = (row.DataContext as Kvn.Core.ServerRow)?.Server; var same = server is not null && ReferenceEquals(row.GetValue(OwnerProperty), server); row.SetValue(OwnerProperty, server);
        var brush = state.Length > 0 ? new RowBarBrushConverter().Conv(state, null) as Brush : null;
        if (state.Length > 0) { wash.Background = new RowBrushConverter().Conv(state, null) as Brush; line.Background = brush; }
        var scale = line.RenderTransform as ScaleTransform ?? new ScaleTransform(); line.RenderTransform = scale; line.RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5);
        if (!same) { Anim.Stop(wash, "Opacity", state.Length > 0 ? 1 : 0); Anim.Stop(line, "Opacity", 0); Anim.Stop(scale, "ScaleX", 0); return; }   // shown, not switched: the final look at once
        switch (state)
        {
            case "target":   // the amber tint fades in, the line sweeps along the row until the connection is up
                Anim.Run(wash, "Opacity", 0, 1, 260); line.Opacity = 1; scale.ScaleX = 0; Anim.Run(scale, "ScaleX", 0, Math.Clamp(GetProgress(row), 0.03, 1), 420);
                break;
            case "current":  // the tint turns green, the line finishes its way and melts away
                Anim.Run(wash, "Opacity", wash.Opacity < 0.5 ? 0 : 0.35, 1, 380); Anim.Stop(scale, "ScaleX", scale.ScaleX); Anim.Run(scale, "ScaleX", scale.ScaleX, 1, 240); line.Opacity = 1; Anim.Run(line, "Opacity", 1, 0, 700, 260);
                break;
            default:         // another server took over (or the VPN went off): the tint fades out, the line stops
                Anim.Run(wash, "Opacity", wash.Opacity, 0, 320); Anim.Run(line, "Opacity", line.Opacity, 0, 500);   // the attempt ended without a connection: the line melts away where it stopped, it does not run back
                break;
        }
    }
}
