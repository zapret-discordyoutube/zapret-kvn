using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
namespace Spike;

/// The side menu (owner 2026-12-21: «группы с заголовками», «можно свернуть до иконок», «иконки обязательно»; 2026-12-22 on 1.0.2, where the pages inside the sections were only a tab row: «где остальные пункты меню?!»).
/// Every page of `Nav` is a line here. Lines of a section's pages are ORDINARY items with an indent, shown and hidden by us (`Kvn.Core.SideMenu`), not nested items of the control: with nested ones folding a
/// section from code broke the control's own bookkeeping (2026-12-22, real clicks on win10): a click was lost, the mark stayed at the section left behind, «invalid vector subscript» ended the program.
/// Folded to icons, a section shows its pages as a list next to its icon.
public sealed partial class MainWindow
{
    readonly Dictionary<string, NavigationViewItem> _rows = new(); readonly Dictionary<string, FontIcon> _arrows = new(); string _openSection = "servers", _marked = ""; bool _marking; MenuFlyout? _sectionList;

    void BuildMenu()
    {
        string group = ""; bool footer = false;
        foreach (var n in Kvn.Ui.Nav.Items)
        {
            if (n.Footer && !footer) { footer = true; NavView.MenuItems.Add(new NavigationViewItemSeparator()); }
            else if (n.Group.Length > 0 && n.Group != group) { group = n.Group; NavView.MenuItems.Add(new NavigationViewItemHeader { Content = n.Group }); }
            bool section = n.Tabs is { Length: > 1 }; AddRow(n.Key, n.Title, n.Glyph, section);
            if (section) foreach (var t in n.Tabs!) AddRow(n.Key + "/" + t.Key, t.Title, t.Glyph, false);
        }   // one list for every section: the footer area of the NavigationView is a small scroll box of its own
        var upd = _rows["updates"];   // a dot on «Обновления» while a new version is offered or waits to be applied
        void Badge() => upd.InfoBadge = _vm.Updates.HasOffer || _vm.Updates.Staged ? new InfoBadge() : null;
        _vm.Updates.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(UpdateVM.HasOffer) or nameof(UpdateVM.Staged)) DispatcherQueue.TryEnqueue(Badge); }; Badge();
        NavView.SelectionChanged += (_, e) =>
        {
            if (_marking || e.SelectedItem is not NavigationViewItem { Tag: string path } || path == _marked) return;
            DispatcherQueue.TryEnqueue(() => Open(path));   // after the event: the control is still changing its choice
        };
        NavView.ItemInvoked += (_, e) => { if (e.InvokedItemContainer is NavigationViewItem { Tag: string path } && _arrows.ContainsKey(path)) DispatcherQueue.TryEnqueue(() => PressSection(path)); };
        NavView.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => DispatcherQueue.TryEnqueue(ShowMenu));
    }

    void AddRow(string path, string title, string glyph, bool section)
    {
        var row = new NavigationViewItem { Tag = path, Icon = new FontIcon { Glyph = glyph } }; AutomationProperties.SetName(row, title);        if (section)
        {
            var arrow = new FontIcon { FontSize = 10, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) }; _arrows[path] = arrow;
            var line = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            line.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }); Grid.SetColumn(arrow, 1); line.Children.Add(arrow);
            row.Content = line; row.HorizontalContentAlignment = HorizontalAlignment.Stretch; row.SelectsOnInvoked = false;   // its page is opened by PressSection
        }
        else row.Content = title;
        if (path.Contains('/')) row.Margin = new Thickness(28, 0, 0, 0);
        _rows[path] = row; NavView.MenuItems.Add(row);
    }

    /// A click on the name of a section: its page (the one it was on); in the folded menu the list of its pages next to the icon.
    void PressSection(string key)
    {
        if (NavView.IsPaneOpen) { Open(key); return; }
        var list = _sectionList = new MenuFlyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop };
        foreach (var t in Kvn.Ui.Nav.Items.First(i => i.Key == key).Tabs!)
        {
            var item = new MenuFlyoutItem { Text = t.Title, Icon = new FontIcon { Glyph = t.Glyph }, Tag = key + "/" + t.Key }; if (key == _key && t.Key == CurrentTab(key)) item.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            item.Click += (_, _) => Open((string)item.Tag); list.Items.Add(item);
        }
        list.ShowAt(_rows[key]);
    }

    string? CurrentTab(string key) => _pages.TryGetValue(key, out var p) && p is Kvn.Ui.Controls.TabHost { CurrentTab: { Length: > 0 } tab } ? tab : null;

    /// Puts the menu in step with the page that is open: which lines are seen, which way the arrows look, where the mark is.
    void ShowMenu()
    {
        if (_key.Length == 0) return;
        bool unfolded = NavView.IsPaneOpen; _openSection = SideMenu.OpenSection(_openSection, _key, _arrows.ContainsKey(_key)); _marked = SideMenu.Marked(_key, CurrentTab(_key), unfolded);
        foreach (var (path, row) in _rows) { var v = SideMenu.Shown(path, _openSection, unfolded) ? Visibility.Visible : Visibility.Collapsed; if (row.Visibility != v) row.Visibility = v; ToolTipService.SetToolTip(row, unfolded ? null : AutomationProperties.GetName(row)); }   // folded to icons, the name is one hover away; unfolded, a tip would only repeat the line and lie over its neighbour
        foreach (var (path, arrow) in _arrows) { arrow.Glyph = path == _openSection ? "\uE70E" : "\uE70D"; _rows[path].SelectsOnInvoked = path == _marked; }   // the control takes the mark only to a line that may be chosen
        _marking = true; try { if (!ReferenceEquals(NavView.SelectedItem, _rows[_marked])) NavView.SelectedItem = _rows[_marked]; } finally { _marking = false; }
    }
}
