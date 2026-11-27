#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class RoutingPage : UserControl, IPage
{
    public RoutingPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { Overflow.Attach(MoreBtn, ("Поднять выше", "\uE70E", vm.RuleUpCmd), ("Опустить ниже", "\uE70D", vm.RuleDownCmd), ("Удалить правило", "\uE74D", vm.RemoveRuleCmd)); }
}
#endif
