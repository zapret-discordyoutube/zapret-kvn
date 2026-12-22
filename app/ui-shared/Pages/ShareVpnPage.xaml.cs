#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ShareVpnPage : UserControl, IPage
{
    public ShareVpnPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { Loaded += (_, _) => vm.Share.SetActive(true); Unloaded += (_, _) => vm.Share.SetActive(false); }
}
#endif
