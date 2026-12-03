#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Controls;

/// A destination with tabs: a selector bar on top, the tab's page below (pages are created lazily and kept).
public sealed class TabHost : UserControl, IPage
{
    readonly NavItem _item; readonly SelectorBar _bar = new(); readonly TextBlock _tabLabel = new() { FontSize = 15, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center }; readonly SlideHost _body = new();
    readonly Dictionary<string, FrameworkElement> _pages = new(); MainVM? _vm; bool _syncing; readonly StackPanel _head = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(36, 14, 36, 0), VerticalAlignment = VerticalAlignment.Center };
    public string CurrentTab { get; private set; } = "";
    public TabHost(NavItem item)
    {
        _item = item;
        var g = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } } };
        var head = _head;
        head.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["PageTitle"] });
        // the tabs are chosen in the side menu now: here only the name of the tab that is open
        _tabLabel.Margin = new Thickness(14, 6, 0, 0); head.Children.Add(_tabLabel);
        foreach (var t in item.Tabs!) _bar.Items.Add(new SelectorBarItem { Text = t.Title, Tag = t.Key }); g.Children.Add(head); Grid.SetRow(_body, 1); g.Children.Add(_body); Content = g;
    }
    public void Attach(MainVM vm) { _vm = vm; if (CurrentTab == "") Select(_item.Tabs![0].Key); }
    public void Select(string key)
    {
        _syncing = true; foreach (var i in _bar.Items) if ((string)i.Tag == key) _bar.SelectedItem = i; _syncing = false; Show(key);
    }
    // The destination title is shown once above the tabs; the page keeps its subtitle and actions.
    static void HideTitle(DependencyObject d)
    {
        var style = (Style)Application.Current.Resources["PageTitle"];
        bool Walk(DependencyObject o)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is TextBlock tb && ReferenceEquals(tb.Style, style)) { tb.Visibility = Visibility.Collapsed; return true; }
                if (Walk(c)) return true;
            }
            return false;
        }
        Walk(d);
    }
    void Show(string key)
    {
        if (_vm == null) return; var keys = _item.Tabs!.Select(t => t.Key).ToList(); int before = keys.IndexOf(CurrentTab), after = keys.IndexOf(key); CurrentTab = key; _tabLabel.Text = "›  " + (_item.Tabs!.FirstOrDefault(t => t.Key == key)?.Title ?? "");
        if (!_pages.TryGetValue(key, out var p)) { p = Nav.CreateLeaf(key); p.DataContext = _vm; _pages[key] = p; if (p is IPage ip) ip.Attach(_vm); p.Loaded += (_, _) => HideTitle(p); if (key is "list" or "subs") SlideHost.Keep(p); }
        _head.Visibility = p is IPage { FullBleed: true } ? Visibility.Collapsed : Visibility.Visible;   // a full-bleed page (the server table) carries its own title in its toolbar row
        _body.SlideTo(p, before < 0 ? 0 : Math.Sign(after - before));   // same spatial move as the main navigation, by the order of the tabs
    }
}
#endif
