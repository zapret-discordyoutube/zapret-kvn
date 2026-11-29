#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
namespace Kvn.Ui.Pages;
public partial class ServersPage : UserControl, IPage
{
    public ServersPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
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
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not ServerRow { IsHeader: false } row) return; vm.SelectedRow = row;
            var f = new MenuFlyout();
            void Add(string t, string g, System.Windows.Input.ICommand c) => f.Items.Add(new MenuFlyoutItem { Text = t, Command = c, Icon = new FontIcon { Glyph = g } });
            Add("Подключиться", "\uE768", vm.ConnectSelectedCmd); Add("Подробности", "\uE946", vm.DetailsCmd); Add("Проверить задержку", "\uE9D9", vm.PingSelectedCmd); Add("Проверить скорость", "\uEC4A", vm.SpeedSelectedCmd); Add("В избранное", "\uE734", vm.FavoriteCmd); f.Items.Add(new MenuFlyoutSeparator());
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
