#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
namespace Kvn.Ui.Pages;
/// The draggable edge of a column title: a thin transparent strip with the «resize» pointer.
sealed class ColumnGrip : Microsoft.UI.Xaml.Controls.Grid
{
    public ColumnGrip() { Width = 8; Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent); ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast); Tag = "grip"; }
}
public partial class ServersPage : UserControl, IPage
{
    public ServersPage() { InitializeComponent(); }

    // ---- the columns: width and visibility of each, written into the header and into every row ----
    static void ApplyColumns(ServerColumns cols, Grid g)
    {
        var all = cols.All; if (g.ColumnDefinitions.Count < all.Count + 1) return;
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i]; var def = g.ColumnDefinitions[i + 1];
            if (c.Stretch) { def.Width = c.Visible ? new GridLength(1, GridUnitType.Star) : new GridLength(0); def.MinWidth = c.Visible ? c.Width : 0; }
            else { def.Width = new GridLength(c.Shown); def.MinWidth = 0; }
        }
        foreach (var child in g.Children.OfType<FrameworkElement>())
        {
            int col = Grid.GetColumn(child); if (Grid.GetColumnSpan(child) > 1 || col < 1 || col > all.Count) continue;
            child.Visibility = all[col - 1].Visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    static Grid? RowGridOf(DependencyObject? container) => (container as ListViewItem)?.ContentTemplateRoot is Grid root ? root.Children.OfType<Grid>().FirstOrDefault(g => g.Tag as string == "rowgrid") : null;
    void ApplyAll(ServerColumns cols)
    {
        ApplyColumns(cols, HeaderGrid); TableBox.MinWidth = 20 + 30 + cols.All.Sum(c => c.Stretch ? (c.Visible ? c.Width : 0) : c.Shown);   // wider than the window: the table scrolls sideways instead of cutting the last columns
        int rows = 0, items = 0;
        if (Table.ItemsPanelRoot is { } panel) foreach (var item in panel.Children) { items++; if (RowGridOf(item) is { } g) { ApplyColumns(cols, g); rows++; } }
        if (Environment.GetEnvironmentVariable("KVN_COLS_DEBUG") is { Length: > 0 } dbg) System.IO.File.AppendAllText(dbg, $"{DateTime.Now:HH:mm:ss.fff} ApplyAll: items {items}, row grids found {rows}, panel {(Table.ItemsPanelRoot is null ? "null" : "ok")}\n");
    }
    void BuildGrips(ServerColumns cols)
    {
        // a column to the left of the name column grows to the right (its right edge is the handle); one to the right of it grows to the left (its left edge), because the name column takes whatever is left
        for (int i = 0; i < cols.All.Count; i++)
        {
            var c = cols.All[i]; if (c.Stretch) continue; bool leftEdge = i + 1 > 2; var grip = new ColumnGrip { HorizontalAlignment = leftEdge ? HorizontalAlignment.Left : HorizontalAlignment.Right }; Grid.SetColumn(grip, i + 1);
            double startX = 0, startW = 0; bool drag = false;
            grip.PointerPressed += (_, e) => { drag = true; grip.CapturePointer(e.Pointer); startX = e.GetCurrentPoint(HeaderGrid).Position.X; startW = c.Width; e.Handled = true; };
            grip.PointerMoved += (_, e) => { if (!drag) return; double dx = e.GetCurrentPoint(HeaderGrid).Position.X - startX; c.Width = leftEdge ? startW - dx : startW + dx; e.Handled = true; };
            grip.PointerReleased += (_, e) => { drag = false; grip.ReleasePointerCapture(e.Pointer); e.Handled = true; };
            grip.PointerCanceled += (_, _) => drag = false; grip.PointerCaptureLost += (_, _) => drag = false;
            HeaderGrid.Children.Add(grip);
        }
    }
    void ShowColumnsMenu(MainVM vm, Windows.Foundation.Point at)
    {
        var f = new MenuFlyout();
        foreach (var c in vm.Columns.All)
        {
            var item = new ToggleMenuFlyoutItem { Text = c.Title, IsChecked = c.Visible, IsEnabled = !c.Stretch }; var col = c;
            item.Click += (_, _) => col.Visible = item.IsChecked; f.Items.Add(item);
        }
        f.Items.Add(new MenuFlyoutSeparator()); f.Items.Add(new MenuFlyoutItem { Text = "Вернуть столбцы по умолчанию", Command = new Cmd(() => vm.Columns.Reset()), Icon = new FontIcon { Glyph = "\uE777" } });
        f.ShowAt(HeaderGrid, new FlyoutShowOptions { Position = at });
    }
    public void Attach(MainVM vm)
    {
        var cols = vm.Columns; ApplyColumns(cols, HeaderGrid); BuildGrips(cols); TableBox.MinWidth = 20 + 30 + cols.All.Sum(c => c.Stretch ? (c.Visible ? c.Width : 0) : c.Shown);
        Table.ContainerContentChanging += (_, a) =>
        {
            if (RowGridOf(a.ItemContainer) is { } g) ApplyColumns(cols, g);
            if (a.Phase == 0) a.RegisterUpdateCallback((_, a2) => { if (RowGridOf(a2.ItemContainer) is { } g2) ApplyColumns(cols, g2); });   // the template of a row is not always built yet in the first phase
        };
        cols.Changed += () => DispatcherQueue.TryEnqueue(() => ApplyAll(cols));
        HeaderGrid.RightTapped += (_, e) => { ShowColumnsMenu(vm, e.GetPosition(HeaderGrid)); e.Handled = true; };
        Table.SelectionChanged += (_, _) => vm.SetSelectedRows(Table.SelectedItems.OfType<ServerRow>());
        Table.DoubleTapped += (_, _) => { if (vm.Selected != null) vm.ConnectSelectedCmd.Execute(null); };
        // Enter on the selected server switches to it, like a double click (arrows move the selection, as in any list)
        // handledEventsToo: the list item takes Enter for itself (it marks the key handled), so a plain KeyDown handler never saw it. The row that has the keyboard focus is the one to switch to, even if the selection did not follow the arrow keys.
        Table.AddHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Table.XamlRoot) as ListViewItem; var row = focused?.Content as ServerRow ?? vm.SelectedRow;
            if (row is null) return; e.Handled = true;
            if (row.IsHeader) { row.ToggleCmd?.Execute(null); return; }
            if (row.Server is null) return; vm.SelectedRow = row; vm.ConnectSelectedCmd.Execute(null);
        }), true);
        Table.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not ServerRow { IsHeader: false } row) return;
            if (vm.MultiCount > 1 && vm.SelectedRows.Contains(row))
            {   // several servers selected and the click is on one of them: the actions are for all of them
                var many = new MenuFlyout(); many.Items.Add(new MenuFlyoutItem { Text = vm.MultiHint, IsEnabled = false });
                void AddM(string t, string g, System.Windows.Input.ICommand c) => many.Items.Add(new MenuFlyoutItem { Text = t, Command = c, Icon = new FontIcon { Glyph = g } });
                AddM("Проверить задержку выбранных", "\uE9D9", vm.PingManyCmd); AddM("Проверить скорость выбранных", "\uEC4A", vm.SpeedManyCmd); AddM("В избранное / убрать из избранного", "\uE734", vm.FavoriteManyCmd);
                AddM("Копировать ссылки", "\uE8C8", vm.CopyLinksManyCmd); many.Items.Add(new MenuFlyoutSeparator()); AddM("Удалить выбранные", "\uE74D", vm.DeleteManyCmd);
                many.ShowAt(Table, new FlyoutShowOptions { Position = e.GetPosition(Table) }); return;
            }
            vm.SelectedRow = row;
            var f = new MenuFlyout();
            void Add(string t, string g, System.Windows.Input.ICommand c) => f.Items.Add(new MenuFlyoutItem { Text = t, Command = c, Icon = new FontIcon { Glyph = g } });
            Add("Подключиться", "\uE768", vm.ConnectSelectedCmd); Add("Подробности", "\uE946", vm.DetailsCmd); Add("Проверить задержку", "\uE9D9", vm.PingSelectedCmd); Add("Проверка пути (IPv4 / IPv6)", "\uE839", vm.PathCheckCmd); Add("Проверить скорость", "\uEC4A", vm.SpeedSelectedCmd); Add("В избранное", "\uE734", vm.FavoriteCmd); f.Items.Add(new MenuFlyoutSeparator());
            var (maskNow, maskChoices) = vm.MaskingMenuFor(row.Server);
            if (maskChoices.Count > 0)
            {
                var sub = new MenuFlyoutSubItem { Text = "Маскировка: " + maskNow.ToLowerInvariant(), Icon = new FontIcon { Glyph = "\uE928" } };
                foreach (var (id, title) in maskChoices) sub.Items.Add(new MenuFlyoutItem { Text = title, Command = new Cmd(() => vm.SetServerMasking(row.Server!, id)) });
                f.Items.Add(sub);
            }
            Add("Копировать ссылку", "\uE8C8", vm.CopyLinkCmd); f.Items.Add(new MenuFlyoutSeparator()); Add("Удалить", "\uE74D", vm.DeleteCmd);
            f.ShowAt(Table, new FlyoutShowOptions { Position = e.GetPosition(Table) });
        };
        ViewFlyout.Attach(ViewBtn, vm);
        Overflow.Attach(MoreBtn, ("Импорт из ссылки…", "\uE896", vm.ImportCmd), ("Свернуть все группы", "\uE70D", vm.CollapseAllCmd), ("Развернуть все группы", "\uE70E", vm.ExpandAllCmd));
    }
}
#endif
