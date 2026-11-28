#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class HistoryPage : UserControl, IPage
{
    public HistoryPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { vm.History.Refresh(); }
}
#endif
