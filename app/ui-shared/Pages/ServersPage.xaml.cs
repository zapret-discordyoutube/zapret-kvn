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
    public bool FullBleed => true;
    /// Measurement only (tools/win10_biglist.ps1): how much time the row handler of this page took and for how many rows.
    public static long RowHandlerTicks; public static int RowHandlerCalls, RowsRealized;
    public ServersPage() { InitializeComponent(); }

    // ---- the columns: width and visibility of each, written into the header and into every row ----
    /// The cells of the optional columns are made only for the columns that are shown (a row of a big list used to carry six hidden ones, and every row of every rebuild paid for them).
    static readonly (string Key, string Path, bool Mono)[] OptionalCells = { ("toserver", "Server.ToServerText", false), ("stability", "Server.StabilityText", false), ("port", "Server.Port", false), ("transport", "Server.Transport", false), ("sni", "Server.Sni", true), ("city", "Server.City", false), ("group", "Server.Group", false), ("services", "Server.ServicesText", false) };
    static void EnsureCells(ServerColumns cols, Grid row)
    {
        foreach (var (key, path, mono) in OptionalCells)
        {
            if (cols.Find(key) is not { Visible: true } c) continue; string tag = "cell:" + key;
            bool exists = false; foreach (var child in row.Children) if (child is FrameworkElement f && f.Tag as string == tag) { exists = true; break; }
            if (exists) continue;
            var cell = new TextBlock { Tag = tag, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Application.Current.Resources[mono ? "Mono" : "Muted"] };
            if (mono) cell.Opacity = 0.75; else cell.FontSize = 13;
            cell.SetBinding(TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding { Path = new PropertyPath(path) }); Grid.SetColumn(cell, At(cols, c) + 1); row.Children.Add(cell);
        }
    }
    /// The light path of a drag: only the widths of the column definitions (no cells made, no visibility pass over every child of every row).
    static void ApplyWidths(ServerColumns cols, Grid g)
    {
        var all = cols.All; if (g.ColumnDefinitions.Count < all.Count + 1) return;
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i]; var def = g.ColumnDefinitions[i + 1]; if (!c.Visible) continue;
            var size = ServerColumns.SizeOf(c); var width = size.Star ? new GridLength(size.Value, GridUnitType.Star) : new GridLength(size.Value); if (def.Width != width) def.Width = width; if (def.MinWidth != size.Min) def.MinWidth = size.Min; if (def.MaxWidth != size.Max) def.MaxWidth = size.Max;
        }
    }
    static void ApplyColumns(ServerColumns cols, Grid g)
    {
        if (g.Tag as string == "rowgrid") EnsureCells(cols, g);
        var all = cols.All; if (g.ColumnDefinitions.Count < all.Count + 1) return;
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i]; var def = g.ColumnDefinitions[i + 1];
            // every shown column is proportional: the window divides its width between them by itself, no sum is calculated here; the stored width is only the weight, the column's own minimum keeps it readable
            var size = ServerColumns.SizeOf(c); def.Width = c.Visible ? (size.Star ? new GridLength(size.Value, GridUnitType.Star) : new GridLength(size.Value)) : new GridLength(0); def.MinWidth = c.Visible ? size.Min : 0; def.MaxWidth = c.Visible ? size.Max : double.PositiveInfinity;   // the flag column is a plain fixed width, the rest share what is left
        }
        foreach (var child in g.Children.OfType<FrameworkElement>())
        {
            int col = Grid.GetColumn(child);
            if (child.Tag as string == "addr" && col >= 1 && col <= all.Count) { child.Visibility = all[col - 1].Visible ? Visibility.Visible : Visibility.Collapsed; continue; }   // the address may run over the empty cells beside it: its own column decides whether it is shown
            if (Grid.GetColumnSpan(child) > 1 || col < 1 || col > all.Count) continue;
            child.Visibility = all[col - 1].Visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    static Grid? RowGridOf(DependencyObject? container) => (container as ListViewItem)?.ContentTemplateRoot is Grid root ? root.Children.OfType<Grid>().FirstOrDefault(g => g.Tag as string == "rowgrid") : null;
    void ApplyAll(ServerColumns cols)
    {
        if (!cols.TakeStructureChanged())   // a drag: widths only, header and the rows in view
        {
            ApplyWidths(cols, HeaderGrid); if (Table.ItemsPanelRoot is { } widthPanel) foreach (var item in widthPanel.Children) if (RowGridOf(item) is { } rg) ApplyWidths(cols, rg);
            return;
        }
        ApplyColumns(cols, HeaderGrid); HideLastGrip(cols);
        int rows = 0, items = 0;
        if (Table.ItemsPanelRoot is { } panel) foreach (var item in panel.Children) { items++; if (RowGridOf(item) is { } g) { ApplyColumns(cols, g); rows++; } }
        if (Environment.GetEnvironmentVariable("KVN_COLS_DEBUG") is { Length: > 0 } dbg) System.IO.File.AppendAllText(dbg, $"{DateTime.Now:HH:mm:ss.fff} ApplyAll: items {items}, row grids found {rows}, panel {(Table.ItemsPanelRoot is null ? "null" : "ok")}\n");
    }
    static int At(ServerColumns cols, ColumnState x) { var all = cols.All; for (int k = 0; k < all.Count; k++) if (ReferenceEquals(all[k], x)) return k; return -1; }
    void BuildGrips(ServerColumns cols)
    {
        // Every column has a handle at its RIGHT edge, and only that edge moves: the columns to the left stay where they are, the ones to the right give or take the room (the table always fills the window).
        // The columns are proportional, so a drag first freezes every shown column at its present pixel width as its weight (nothing jumps), then moves the room between the dragged column and the ones to its right.
        for (int i = 0; i < cols.All.Count; i++)
        {
            var c = cols.All[i]; int index = i; var grip = new ColumnGrip { HorizontalAlignment = HorizontalAlignment.Right, Tag = "grip" }; Grid.SetColumn(grip, i + 1);
            double startX = 0, startW = 0, sumRight = 0, sumExtra = 0; List<(ColumnState Col, double W)> right = new(); bool drag = false;
            grip.PointerPressed += (_, e) =>
            {
                right = cols.All.Skip(index + 1).Where(x => x.Visible).Select(x => (x, x.Key == "country" ? x.Width : HeaderGrid.ColumnDefinitions[At(cols, x) + 1].ActualWidth)).ToList();
                if (right.Count == 0 || !c.Visible) return;   // the last column has no right neighbour to trade room with
                cols.Batch(() => { foreach (var x in cols.All.Where(x => x.Visible && x.Key != "country")) { x.Width = HeaderGrid.ColumnDefinitions[At(cols, x) + 1].ActualWidth; x.Manual = true; } });   // freeze: weights = the widths on the screen now; from here on the person's widths rule
                right = right.Select(r => (r.Col, r.Col.Width)).ToList(); startW = c.Width;   // read back after the freeze
                sumRight = right.Sum(r => r.W); sumExtra = right.Sum(r => Math.Max(0, r.W - r.Col.EffectiveMin)); drag = true; grip.CapturePointer(e.Pointer); startX = e.GetCurrentPoint(HeaderGrid).Position.X; e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (!drag) return; double dx = e.GetCurrentPoint(HeaderGrid).Position.X - startX; e.Handled = true;
                if (c.Key == "country") { c.Width = startW + dx; return; }   // a fixed column: the proportional ones to its right share what is left by themselves
                ApplyDrag(cols, c, startW, right, dx);
            };
            grip.PointerReleased += (_, e) => { drag = false; grip.ReleasePointerCapture(e.Pointer); e.Handled = true; };
            grip.PointerCanceled += (_, _) => drag = false; grip.PointerCaptureLost += (_, _) => drag = false;
            HeaderGrid.Children.Add(grip);
        }
        HideLastGrip(cols);
    }
    /// One pointer move of a column edge: the room is traded between the dragged column and the ones to its right. Shared by the real handler and the measurement run.
    public static void ApplyDrag(ServerColumns cols, ColumnState c, double startW, List<(ColumnState Col, double W)> right, double dx)
    {
        var (dragged, shares) = ColumnResize.Move(startW, c.EffectiveMin, right.Select(r => r.W).ToArray(), right.Select(r => r.Col.EffectiveMin).ToArray(), dx);
        cols.Batch(() => { for (int k = 0; k < right.Count; k++) right[k].Col.Width = shares[k]; c.Width = dragged; });
    }
    /// The last shown column has no right neighbour, so its handle would do nothing: it is not shown.
    void HideLastGrip(ServerColumns cols)
    {
        int last = cols.All.ToList().FindLastIndex(x => x.Visible);
        foreach (var g in HeaderGrid.Children.OfType<ColumnGrip>()) if (Grid.GetColumn(g) - 1 == last) g.Visibility = Visibility.Collapsed;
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
        var cols = vm.Columns; ApplyColumns(cols, HeaderGrid); BuildGrips(cols);
        vm.CtrlDown = () => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);   // Ctrl+click on a header adds a sort key
        Table.ContainerContentChanging += (_, a) =>
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); RowHandlerCalls++; if (a.Phase == 0 && !a.InRecycleQueue) RowsRealized++;
            if (RowGridOf(a.ItemContainer) is { } g) ApplyColumns(cols, g);
            if (a.Phase == 0) a.RegisterUpdateCallback((_, a2) => { long t1 = System.Diagnostics.Stopwatch.GetTimestamp(); if (RowGridOf(a2.ItemContainer) is { } g2) ApplyColumns(cols, g2); RowHandlerTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t1; });   // the template of a row is not always built yet in the first phase
            RowHandlerTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        };
        bool applyQueued = false;   // one drag step sets many widths: the table is written once per turn of the dispatcher
        cols.Changed += () => { if (applyQueued) return; applyQueued = true; DispatcherQueue.Post(() => { applyQueued = false; ApplyAll(cols); }); };
        HeaderGrid.RightTapped += (_, e) => { ShowColumnsMenu(vm, e.GetPosition(HeaderGrid)); e.Handled = true; };
        Table.SelectionChanged += (_, _) => vm.SetSelectedRows(Table.SelectedItems.OfType<ServerRow>());
        // a click anywhere on a group row (owner 2026-12-05: «clicking on a row should expand or collapse the subscription») folds or unfolds it, like its chevron; the chevron's own button keeps its click
        Table.Tapped += (_, e) => { if (e.OriginalSource is TextBlock { Tag: "service-mark", DataContext: ServerRow { Server: { } marked } }) { e.Handled = true; _ = vm.ShowComplaint(marked); return; } if (HeaderRowOf(e.OriginalSource) is { } header) { header.ToggleCmd?.Execute(null); e.Handled = true; } };
        Table.DoubleTapped += (_, e) => { if ((e.OriginalSource as FrameworkElement)?.DataContext is ServerRow { IsHeader: true }) return; if (vm.Selected != null) vm.ConnectSelectedCmd.Execute(null); };   // a double click on a group row never connects the server selected before
        // Enter on the selected server switches to it, like a double click (arrows move the selection, as in any list)
        // handledEventsToo: the list item takes Enter for itself (it marks the key handled), so a plain KeyDown handler never saw it. The row that has the keyboard focus is the one to switch to, even if the selection did not follow the arrow keys.
        Table.AddHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        {
            bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            var hk = Hotkeys.Find(Hotkeys.List, e.Key.ToString(), ctrl); if (hk is null) return;
            bool many = vm.MultiCount > 1;
            if (hk == Hotkeys.Stop) { if (vm.StopChecks()) e.Handled = true; return; }   // Esc does nothing else here while no check runs (the window's own Esc closes a folder)
            if (hk == Hotkeys.Filter) { FilterBox.Focus(Microsoft.UI.Xaml.FocusState.Keyboard); FilterBox.SelectAll(); e.Handled = true; return; }
            if (hk == Hotkeys.FindWorking) { vm.FindWorkingCmd.Execute(null); e.Handled = true; return; }
            if (hk == Hotkeys.Ping) { (many ? vm.PingManyCmd : vm.Selected is not null ? vm.PingSelectedCmd : vm.PingAllCmd).Execute(null); e.Handled = true; return; }
            if (hk == Hotkeys.Speed) { (many ? vm.SpeedManyCmd : vm.Selected is not null ? vm.SpeedSelectedCmd : vm.SpeedAllCmd).Execute(null); e.Handled = true; return; }
            if (hk == Hotkeys.CopyLink) { if (many) vm.CopyLinksManyCmd.Execute(null); else if (vm.Selected is not null) vm.CopyLinkCmd.Execute(null); else return; e.Handled = true; return; }
            if (hk == Hotkeys.Favorite) { if (many) vm.FavoriteManyCmd.Execute(null); else if (vm.Selected is not null) vm.FavoriteCmd.Execute(null); else return; e.Handled = true; return; }
            if (hk == Hotkeys.Details) { if (vm.Selected is null) return; vm.DetailsCmd.Execute(null); e.Handled = true; return; }
            if (hk == Hotkeys.Delete) { if (vm.Selected is null) return; _ = vm.DeleteSelectedConfirmedAsync(); e.Handled = true; return; }
            // Enter: the row that has the keyboard focus is the one to switch to (a header folds or unfolds), even if the selection did not follow the arrow keys. handledEventsToo: the list item takes Enter for itself.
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
                void AddM(string t, string g, System.Windows.Input.ICommand c, Hotkey? hk = null) => many.Items.Add(new MenuFlyoutItem { Text = t, Command = c, Icon = new FontIcon { Glyph = g }, KeyboardAcceleratorTextOverride = hk?.Text ?? "" });
                AddM("Проверить задержку выбранных", "\uE9D9", vm.PingManyCmd, Hotkeys.Ping); AddM("Проверить скорость выбранных", "\uEC4A", vm.SpeedManyCmd, Hotkeys.Speed); AddM("В избранное / убрать из избранного", "\uE734", vm.FavoriteManyCmd, Hotkeys.Favorite);
                AddM("Копировать ссылки", "\uE8C8", vm.CopyLinksManyCmd, Hotkeys.CopyLink); many.Items.Add(new MenuFlyoutSeparator()); AddM("Удалить выбранные", "\uE74D", vm.DeleteManyCmd);
                many.ShowAt(Table, new FlyoutShowOptions { Position = e.GetPosition(Table) }); return;
            }
            vm.SelectedRow = row;
            var f = new MenuFlyout();
            void Add(string t, string g, System.Windows.Input.ICommand c, Hotkey? hk = null) => f.Items.Add(new MenuFlyoutItem { Text = t, Command = c, Icon = new FontIcon { Glyph = g }, KeyboardAcceleratorTextOverride = hk?.Text ?? "" });
            Add("Подключиться", "\uE768", vm.ConnectSelectedCmd, Hotkeys.Connect); Add("Подробности", "\uE946", vm.DetailsCmd, Hotkeys.Details); Add("Проверить задержку", "\uE9D9", vm.PingSelectedCmd, Hotkeys.Ping); Add("Проверка пути (IPv4 / IPv6)", "\uE839", vm.PathCheckCmd); Add("Проверить скорость", "\uEC4A", vm.SpeedSelectedCmd, Hotkeys.Speed); Add("В избранное", "\uE734", vm.FavoriteCmd, Hotkeys.Favorite); f.Items.Add(new MenuFlyoutSeparator());
            var (maskNow, maskChoices) = vm.MaskingMenuFor(row.Server);
            if (maskChoices.Count > 0)
            {
                var sub = new MenuFlyoutSubItem { Text = "Маскировка: " + maskNow.ToLowerInvariant(), Icon = new FontIcon { Glyph = "\uE928" } };
                foreach (var (id, title) in maskChoices) sub.Items.Add(new MenuFlyoutItem { Text = title, Command = new Cmd(() => vm.SetServerMasking(row.Server!, id)) });
                f.Items.Add(sub);
            }
            if (row.Server is { Ours: true }) Add("Сообщить о проблеме…", ((char)0xE730).ToString(), vm.ComplainCmd);
            Add("Копировать ссылку", "\uE8C8", vm.CopyLinkCmd, Hotkeys.CopyLink); f.Items.Add(new MenuFlyoutSeparator()); Add("Удалить", "\uE74D", new Cmd(() => _ = vm.DeleteSelectedConfirmedAsync()), Hotkeys.Delete);
            f.ShowAt(Table, new FlyoutShowOptions { Position = e.GetPosition(Table) });
        };
        ViewFlyout.Attach(ViewBtn, vm);
        Overflow.Attach(MoreBtn, ("Импорт из ссылки…", "\uE896", vm.ImportCmd), ("Свернуть все группы", "\uE70D", vm.CollapseAllCmd), ("Развернуть все группы", "\uE70E", vm.ExpandAllCmd));
    }

    /// The group row under a click, or null for a server row and for a click on a button inside the row (the chevron folds by itself; counting that click here too would fold and unfold at once).
    static ServerRow? HeaderRowOf(object? source)
    {
        if ((source as FrameworkElement)?.DataContext is not ServerRow { IsHeader: true } row) return null;
        for (var e = source as DependencyObject; e is not null and not ListViewItem; e = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(e)) if (e is ButtonBase) return null;
        return row;
    }
}
#endif
