#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class SubscriptionsPage : UserControl, IPage
{
    public SubscriptionsPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { Overflow.Attach(MoreBtn, ("Обновить выбранную", "\uE72C", vm.UpdateSubCmd), ("Удалить подписку", "\uE74D", vm.RemoveSubCmd)); }
}
#endif
