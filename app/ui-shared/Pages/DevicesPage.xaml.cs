#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class DevicesPage : UserControl, IPage
{
    public DevicesPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { Loaded += (_, _) => vm.Devices.SetActive(true); Unloaded += (_, _) => vm.Devices.SetActive(false); }
}
#endif
