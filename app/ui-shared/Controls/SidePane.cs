#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
namespace Kvn.Ui.Controls;

/// The side menu: one flat list of all pages (`Nav.Menu`) under small group headings. Nothing in it opens, closes or moves: the only thing that changes is the mark, which glides to the page that is open.
/// Folded, it keeps the icons at the very same heights and hides the words. Own control instead of NavigationView (its folding sections jumped and lost clicks, 2026-12-22); the measures are `Kvn.Core.SideMenu`.
public sealed class SidePane : UserControl
{
    public const double FoldedLength = 48;
    sealed record Line(Button Row, FontIcon Icon, string Tone, TextBlock Text, InfoBadge Badge);
    sealed record Head(Grid Box, TextBlock Text, Rectangle Rule);
    readonly Dictionary<string, Line> _lines = new(); readonly List<Head> _heads = new(); readonly StackPanel _list = new() { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled, TabFocusNavigation = KeyboardNavigationMode.Once };
    readonly Grid _mark = new() { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 1, 6, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed }; readonly TranslateTransform _markAt = new(); readonly Border _pill = new() { Width = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled }; Storyboard? _glide; double _row, _head; bool _open = true; double _length = 212; string _marked = "";
    static Style Look(string key) => (Style)Application.Current.Resources[key];

    /// A line was pressed.
    public event Action<string>? Chosen;
    public event Action? PaneToggled;
    public string Marked => _marked;

    public SidePane()
    {
        string group = "";
        foreach (var m in Nav.Menu)
        {
            if (m.Group != group) { group = m.Group; AddHead(group); }
            AddLine(m);
        }
        var fill = new Border { Style = Look("MenuMarkFill") }; _pill.Style = Look("MenuMarkPill"); _mark.Children.Add(fill); _mark.Children.Add(_pill); _mark.RenderTransform = _markAt;
        var body = new Grid { Margin = new Thickness(0, SideMenu.Edge, 0, SideMenu.Edge) }; body.Children.Add(_mark); body.Children.Add(_list); _scroll.Content = body; Content = _scroll; Width = _length;
        SizeChanged += (_, _) => Fit();
    }

    void AddHead(string title)
    {
        var text = new TextBlock { Text = title, Style = Look("MenuHead"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 8, 5) }; var rule = new Rectangle { Style = Look("MenuRule"), Height = 1, Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var box = new Grid(); box.Children.Add(text); box.Children.Add(rule); AutomationProperties.SetHeadingLevel(text, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2); _heads.Add(new Head(box, text, rule)); _list.Children.Add(box);
    }

    void AddLine(MenuLine m)
    {
        string tone = m.Group.Length == 0 ? "MenuIconOn" : "MenuIcon" + _heads.Count;   // a colour of its own for every group
        var icon = new FontIcon { Glyph = m.Glyph, FontSize = 15, Style = Look(tone) }; var text = new TextBlock { Text = m.Title, Style = Look("MenuText") }; var badge = new InfoBadge { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var line = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(36) }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        line.Children.Add(icon); Grid.SetColumn(text, 1); line.Children.Add(text); Grid.SetColumn(badge, 2); line.Children.Add(badge);
        var row = new Button { Style = Look("MenuLine"), Content = line, Tag = m.Path, Margin = new Thickness(6, 1, 6, 1) }; AutomationProperties.SetName(row, m.Title); row.Click += (_, _) => Chosen?.Invoke(m.Path);
        _lines[m.Path] = new Line(row, icon, tone, text, badge); _list.Children.Add(row);
    }

    /// Heights follow the height of the window; the mark is moved without a glide, because the line itself has moved.
    void Fit()
    {
        var (row, head) = SideMenu.Fit(ActualHeight, _lines.Count, _heads.Count); if (row == _row) return; _row = row; _head = head;
        foreach (var l in _lines.Values) l.Row.Height = row - 2; foreach (var h in _heads) h.Box.Height = head; _mark.Height = row - 2; _pill.Height = Math.Round(row * 0.55); Place(false);
    }

    double TopOf(string path) { double y = 0; foreach (var c in _list.Children) { if (c is Button { Tag: string p }) { if (p == path) return y; y += _row; } else y += _head; } return y; }

    void Place(bool glide)
    {
        if (_marked.Length == 0 || _row == 0) return; double to = TopOf(_marked); bool first = _mark.Visibility == Visibility.Collapsed; _mark.Visibility = Visibility.Visible; double from = _markAt.Y; _glide?.Stop(); _markAt.Y = to; if (!glide || first || from == to) return;
        var move = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(170), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }; Storyboard.SetTarget(move, _markAt); Storyboard.SetTargetProperty(move, "Y"); _glide = new Storyboard { FillBehavior = FillBehavior.Stop }; _glide.Children.Add(move); _glide.Begin();
    }

    /// The page that is open: its line gets the mark and the bold name.
    public void Mark(string path)
    {
        if (path == _marked || !_lines.TryGetValue(path, out var to)) return;
        if (_lines.TryGetValue(_marked, out var was)) { was.Text.Style = Look("MenuText"); AutomationProperties.SetItemStatus(was.Row, ""); }
        to.Text.Style = Look("MenuTextOn"); AutomationProperties.SetItemStatus(to.Row, "открыта"); _marked = path; Place(true); if (_scroll.ScrollableHeight > 0) to.Row.StartBringIntoView();
    }

    public void SetBadge(string path, bool on) { if (_lines.TryGetValue(path, out var l)) l.Badge.Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

    /// The line of a page; for the name of a section (the tour says `servers`) the first page of it.
    public FrameworkElement? Row(string path) => _lines.TryGetValue(path, out var l) ? l.Row : _lines.FirstOrDefault(x => x.Key.StartsWith(path + "/", StringComparison.Ordinal)).Value?.Row;

    public bool IsPaneOpen
    {
        get => _open;
        set
        {
            if (_open == value) return; _open = value; Width = value ? _length : FoldedLength;
            foreach (var l in _lines.Values) { l.Text.Visibility = value ? Visibility.Visible : Visibility.Collapsed; ToolTipService.SetToolTip(l.Row, value ? null : l.Text.Text); }   // a tip only where the word is not seen
            foreach (var h in _heads) { h.Text.Visibility = value ? Visibility.Visible : Visibility.Collapsed; h.Rule.Visibility = value ? Visibility.Collapsed : Visibility.Visible; }
            PaneToggled?.Invoke();
        }
    }
    public double OpenPaneLength { get => _length; set { _length = value; if (_open) Width = value; } }
}
#endif
