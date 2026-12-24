#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ShareVpnPage : UserControl, IPage
{
    public ShareVpnPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { }   // open or not is said by MainWindow.Go: this page stays in the tree
}
#endif
