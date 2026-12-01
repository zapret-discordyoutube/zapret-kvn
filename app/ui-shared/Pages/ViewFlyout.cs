using Kvn.Core; using Kvn.Services.Servers;
using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Controls; using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Pages;

/// The «Вид» panel of the server list: the user picks the grouping levels in their own order, the sort keys and the filters (owner 2026-11-28: "group, filter and sort however and whatever they want").
/// It only presents and edits the three settings (`GroupBy`, `GroupSmart`, `SortBy`) and the filter properties of the view model; every rule is in `Kvn.Services.Servers`.
public static class ViewFlyout
{
    static readonly (string Title, string Mode)[] Presets = { ("Без групп", ""), ("По подписке", "source"), ("По стране", "country"), ("Страна › протокол", "country+type"), ("Страна › сервер", "country+server+type"), ("Подписка › страна", "source+country") };

    public static void Attach(Button button, MainVM vm)
    {
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft }; var host = new ScrollViewer { MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Auto };
        void Render() => host.Content = Build(vm, Render);
        flyout.Opening += (_, _) => Render(); flyout.Content = host; button.Flyout = flyout;
    }

    /// Screenshot runs only: the same content as a plain element (a flyout is not part of a render).
    public static FrameworkElement Content(MainVM vm) => Build(vm, () => { });

    static FrameworkElement Build(MainVM vm, Action again)
    {
        var cfg = vm.Cfg; var panel = new StackPanel { Width = 400, Spacing = 8, Padding = new Thickness(4, 4, 4, 8), Margin = new Thickness(0, 0, 18, 0) };   // the right margin is the lane of the scrollbar: it must not lie over the buttons
        // ---- how the list is shown ----
        panel.Children.Add(Head("Показывать", first: true)); var modes = new Grid { ColumnSpacing = 6 }; modes.ColumnDefinitions.Add(new ColumnDefinition()); modes.ColumnDefinitions.Add(new ColumnDefinition());
        var tree = Chip("Список с группами", cfg.ListMode == "tree"); tree.HorizontalAlignment = HorizontalAlignment.Stretch; tree.Margin = new Thickness(0); tree.Click += (_, _) => { cfg.ListMode = "tree"; again(); };
        var pages = Chip("Папки (по страницам)", cfg.ListMode == "pages"); pages.HorizontalAlignment = HorizontalAlignment.Stretch; pages.Margin = new Thickness(0); Grid.SetColumn(pages, 1); pages.Click += (_, _) => { cfg.ListMode = "pages"; again(); };
        modes.Children.Add(tree); modes.Children.Add(pages); panel.Children.Add(modes);
        // ---- grouping ----
        panel.Children.Add(Head("Группировка")); var chips = new Grid { ColumnSpacing = 6, RowSpacing = 6 }; chips.ColumnDefinitions.Add(new ColumnDefinition()); chips.ColumnDefinitions.Add(new ColumnDefinition()); int n = 0;
        foreach (var (title, mode) in Presets) { var chosen = cfg.GroupBy == mode; var b = Chip(title, chosen); b.Click += (_, _) => { cfg.GroupBy = mode; again(); }; b.HorizontalAlignment = HorizontalAlignment.Stretch; b.Margin = new Thickness(0); if (n % 2 == 0) chips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Grid.SetRow(b, n / 2); Grid.SetColumn(b, n % 2); chips.Children.Add(b); n++; }
        panel.Children.Add(chips);
        var levels = GroupLevels.Parse(cfg.GroupBy).ToList();
        void SaveLevels() { cfg.GroupBy = GroupLevels.Join(levels); again(); }
        for (int i = 0; i < levels.Count; i++)
        {
            int at = i; var row = Row($"{i + 1}.  {GroupLevels.Title(levels[i])}");
            Tools(row).Children.Add(Tool("", "Выше", () => { if (at > 0) { (levels[at - 1], levels[at]) = (levels[at], levels[at - 1]); SaveLevels(); } }, at > 0));
            Tools(row).Children.Add(Tool("", "Ниже", () => { if (at < levels.Count - 1) { (levels[at + 1], levels[at]) = (levels[at], levels[at + 1]); SaveLevels(); } }, at < levels.Count - 1));
            Tools(row).Children.Add(Tool("", "Убрать уровень", () => { levels.RemoveAt(at); SaveLevels(); }, true)); panel.Children.Add(Boxed(row));
        }
        var free = Enum.GetValues<GroupLevel>().Where(l => !levels.Contains(l)).ToList();
        if (levels.Count < GroupLevels.Max && free.Count > 0)
        {
            var add = new Button { Content = "＋ Добавить уровень", HorizontalAlignment = HorizontalAlignment.Left }; var menu = new MenuFlyout();
            foreach (var l in free) { var level = l; var item = new MenuFlyoutItem { Text = GroupLevels.Title(level) }; item.Click += (_, _) => { levels.Add(level); SaveLevels(); }; menu.Items.Add(item); }
            add.Flyout = menu; panel.Children.Add(add);
        }
        var smart = new ToggleSwitch { Header = "Умная группировка", OnContent = "Пропускать уровень, где у всех одно значение", OffContent = "Показывать все уровни", IsOn = cfg.GroupSmart }; smart.Toggled += (_, _) => cfg.GroupSmart = smart.IsOn; panel.Children.Add(smart);
        // ---- sorting ----
        panel.Children.Add(Head("Сортировка"));
        var keys = SortKey.Parse(cfg.SortBy).ToList(); void SaveKeys() { cfg.SortBy = SortKey.Join(keys); again(); }
        for (int i = 0; i < keys.Count; i++)
        {
            int at = i; var key = keys[i]; var row = Row($"{i + 1}.  {SortKey.Title(key.Column)}");
            Tools(row).Children.Add(Tool(key.Descending ? "" : "", key.Descending ? "По убыванию" : "По возрастанию", () => { keys[at] = key with { Descending = !key.Descending }; SaveKeys(); }, true));
            Tools(row).Children.Add(Tool("", "Выше", () => { if (at > 0) { (keys[at - 1], keys[at]) = (keys[at], keys[at - 1]); SaveKeys(); } }, at > 0));
            Tools(row).Children.Add(Tool("", "Ниже", () => { if (at < keys.Count - 1) { (keys[at + 1], keys[at]) = (keys[at], keys[at + 1]); SaveKeys(); } }, at < keys.Count - 1));
            Tools(row).Children.Add(Tool("", "Убрать", () => { keys.RemoveAt(at); SaveKeys(); }, true)); panel.Children.Add(Boxed(row));
        }
        var freeKeys = SortKey.Columns.Where(c => keys.All(k => k.Column != c)).ToList();
        if (freeKeys.Count > 0)
        {
            var add = new Button { Content = "＋ Добавить ключ сортировки", HorizontalAlignment = HorizontalAlignment.Left }; var menu = new MenuFlyout();
            foreach (var c in freeKeys) { var column = c; var item = new MenuFlyoutItem { Text = SortKey.Title(column) }; item.Click += (_, _) => { keys.Add(new SortKey(column, false)); SaveKeys(); }; menu.Items.Add(item); }
            add.Flyout = menu; panel.Children.Add(add);
        }
        // ---- filters ----
        panel.Children.Add(Head("Фильтры"));
        panel.Children.Add(Combo("Страна", vm.CountryOptions, vm.CountryFilter, v => vm.CountryFilter = v)); panel.Children.Add(Combo("Подписка", vm.SourceOptions, vm.SourceFilter, v => vm.SourceFilter = v));
        panel.Children.Add(Combo("Ядро", vm.CoreOptions, vm.CoreFilter, v => vm.CoreFilter = v));
        panel.Children.Add(Combo("Состояние", new[] { "Отвечает", "Не отвечает", "Не проверялся" }, vm.StatusFilter switch { "alive" => "Отвечает", "dead" => "Не отвечает", "unknown" => "Не проверялся", _ => "" }, v => vm.StatusFilter = v switch { "Отвечает" => "alive", "Не отвечает" => "dead", "Не проверялся" => "unknown", _ => "" }));
        var fav = new ToggleSwitch { Header = "Только избранные", IsOn = vm.FavOnly }; fav.Toggled += (_, _) => vm.FavOnly = fav.IsOn; panel.Children.Add(fav);
        var clear = new Button { Content = "Сбросить фильтры", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = vm.HasFilter }; clear.Click += (_, _) => { vm.ClearFiltersCmd.Execute(null); again(); }; panel.Children.Add(clear);
        return panel;
    }

    /// A section title: small, spaced capitals over a thin line (the first one has no line above it).
    static FrameworkElement Head(string text, bool first = false)
    {
        var box = new StackPanel { Spacing = 8, Margin = new Thickness(0, first ? 0 : 10, 0, 0) };
        if (!first) box.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128)) });
        box.Children.Add(new TextBlock { Text = text.ToUpperInvariant(), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 11, CharacterSpacing = 60, Opacity = 0.72 }); return box;
    }
    static Button Chip(string text, bool chosen) { var b = Chip0(text, chosen); if (chosen) b.Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"]; return b; }
    static Button Chip0(string text, bool chosen) => new() { Content = text, Padding = new Thickness(12, 4, 12, 4), CornerRadius = new CornerRadius(8), MinHeight = 34, Margin = new Thickness(0, 0, 6, 6), Background = chosen ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128)) };
    static Grid Row(string title)
    {
        var g = new Grid { ColumnSpacing = 4 }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 }; Grid.SetColumn(tools, 1); g.Children.Add(tools); return g;
    }
    static StackPanel Tools(Grid row) => (StackPanel)row.Children[1];
    static Border Boxed(Grid row) => new() { Child = row, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(24, 128, 128, 128)), Padding = new Thickness(0, 2, 4, 2) };
    static Button Tool(string glyph, string tip, Action click, bool enabled)
    {
        var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") }, Padding = new Thickness(8, 6, 8, 6), MinWidth = 32, MinHeight = 32, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), IsEnabled = enabled };
        ToolTipService.SetToolTip(b, tip); b.Click += (_, _) => click(); return b;
    }
    static FrameworkElement Combo(string header, IEnumerable<string> options, string current, Action<string> set)
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch }; box.Items.Add("Любой"); foreach (var o in options) box.Items.Add(o);
        box.SelectedItem = current.Length > 0 && box.Items.Contains(current) ? current : "Любой"; box.SelectionChanged += (_, _) => { if (box.SelectedItem is string s) set(s == "Любой" ? "" : s); };
        return box;
    }
}
