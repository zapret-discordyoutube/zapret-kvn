#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
namespace Kvn.Ui.Pages;
public partial class SubscriptionsPage : UserControl, IPage
{
    public SubscriptionsPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
        Overflow.Attach(MoreBtn, ("Параметры подписки…", "\uE713", vm.SubSettingsCmd), ("Подробности", "\uE946", vm.SubDetailsCmd), ("Обновить выбранную", "\uE72C", vm.UpdateSubCmd), ("Обновить только через VPN", "\uE774", vm.UpdateSubViaVpnCmd), ("Обновить только напрямую", "\uE839", vm.UpdateSubDirectCmd), ("Копировать адрес подписки", "\uE8C8", vm.CopySubscriptionAddressCmd), ("Удалить подписку", "\uE74D", vm.RemoveSubCmd));
        // the same menu on the right button over a row; a double click opens the details
        List.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not SubscriptionItem item) return; vm.SelectedSub = item;
            var f = new MenuFlyout(); foreach (var i in RowMenu(vm)) f.Items.Add(i);
            f.ShowAt(List, new FlyoutShowOptions { Position = e.GetPosition(List) });
        };
        List.DoubleTapped += (_, _) => { if (vm.SelectedSub != null) vm.SubDetailsCmd.Execute(null); };
    }

    /// The row menu of a subscription (also drawn over the page in the screenshot run, so the picture is the real menu).
    public static List<MenuFlyoutItemBase> RowMenu(MainVM vm)
    {
        var items = new List<MenuFlyoutItemBase>();
        void Add(string t, string g, System.Windows.Input.ICommand c) => items.Add(new MenuFlyoutItem { Text = t, Command = c, Icon = new FontIcon { Glyph = g } });
        Add("Параметры подписки…", "\uE713", vm.SubSettingsCmd); Add("Подробности", "\uE946", vm.SubDetailsCmd); Add("Обновить", "\uE72C", vm.UpdateSubCmd);
        Add("Обновить только через VPN", "\uE774", vm.UpdateSubViaVpnCmd); Add("Обновить только напрямую", "\uE839", vm.UpdateSubDirectCmd);
        Add("Копировать адрес подписки", "\uE8C8", vm.CopySubscriptionAddressCmd); items.Add(new MenuFlyoutSeparator()); Add("Удалить", "\uE74D", vm.RemoveSubCmd);
        return items;
    }
}
#endif
