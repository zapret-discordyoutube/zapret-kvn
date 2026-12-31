using Kvn.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
namespace Kvn.Ui.Controls;

/// «Обрывы по дням»: a bar for every day of the last thirty, the most troubled one with its number, a day under the pointer with its date.
public sealed class BreakDaysChart : UserControl
{
    public static readonly DependencyProperty DaysProperty = DependencyProperty.Register(nameof(Days), typeof(object), typeof(BreakDaysChart), new PropertyMetadata(null, (d, _) => ((BreakDaysChart)d).Redraw()));
    public object? Days { get => GetValue(DaysProperty); set => SetValue(DaysProperty, value); }
    readonly Canvas _c = new() { Background = new SolidColorBrush(Colors.Transparent), Height = 150 }; int _hover = -1; const double Top = 24, Bottom = 126;
    public BreakDaysChart()
    {
        Content = _c; SizeChanged += (_, _) => Redraw(); ActualThemeChanged += (_, _) => Redraw(); _c.PointerExited += (_, _) => { _hover = -1; Redraw(); };
        _c.PointerMoved += (_, e) => { if (Days is not IReadOnlyList<BreakDay> { Count: > 0 } days || ActualWidth < 60) return; int at = Math.Clamp((int)(e.GetCurrentPoint(_c).Position.X / (ActualWidth / days.Count)), 0, days.Count - 1); if (at != _hover) { _hover = at; Redraw(); } };
    }
    void Redraw()
    {
        _c.Children.Clear(); bool dark = ActualTheme == ElementTheme.Dark; double width = ActualWidth; _c.Width = Math.Max(0, width); if (width < 60 || Days is not IReadOnlyList<BreakDay> { Count: > 0 } days) return;
        double slot = width / days.Count, bar = Math.Max(3, slot * 0.72); int most = Math.Max(1, days.Max(d => d.Count)), peak = days.Select((d, i) => (d.Count, i)).OrderByDescending(x => x.Count).ThenByDescending(x => x.i).First().i;
        void Say(string text, double x, double y) { var t = ChartKit.Text(text, ChartKit.Muted(dark), 11); t.Measure(new Size(200, 20)); Canvas.SetLeft(t, Math.Clamp(x - t.DesiredSize.Width / 2, 0, width - t.DesiredSize.Width)); Canvas.SetTop(t, y); _c.Children.Add(t); }
        for (int i = 0; i < days.Count; i++)
        {
            double height = days[i].Count == 0 ? 2 : Math.Max(6, (Bottom - Top) * days[i].Count / most), x = slot * i + (slot - bar) / 2; var r = new Rectangle { Width = bar, Height = height, RadiusX = 3, RadiusY = 3, Fill = ChartKit.B(days[i].Count == 0 ? ChartKit.GridLine(dark) : ChartKit.Series(0, dark)) };
            Canvas.SetLeft(r, x); Canvas.SetTop(r, Bottom - height); _c.Children.Add(r); if (i % 7 == 0 && i + 3 < days.Count || i == days.Count - 1) Say(days[i].Day.ToString("dd.MM"), x + bar / 2, Bottom + 6);
        }
        int told = _hover >= 0 && _hover < days.Count ? _hover : days[peak].Count > 0 ? peak : -1; if (told >= 0) Say(_hover >= 0 ? $"{days[told].Day:dd.MM}: {days[told].Count}" : days[told].Count.ToString(), slot * told + slot / 2, Math.Max(0, Bottom - (days[told].Count == 0 ? 2 : Math.Max(6, (Bottom - Top) * days[told].Count / most)) - 18));
    }
}
