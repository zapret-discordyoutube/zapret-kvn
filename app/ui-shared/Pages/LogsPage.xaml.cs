using Kvn.Core;
#if WPF
using System.Windows.Controls;
#else
using Microsoft.UI.Xaml.Controls;
#endif
namespace Kvn.Ui.Pages;
public partial class LogsPage : UserControl, IPage
{
    public LogsPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainVM.LogVisible) && vm.LogVisible.Count > 0) LogList.ScrollIntoView(vm.LogVisible[^1]); };
    }
}
