#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ZapretPage : UserControl, IPage
{
    public ZapretPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { }
}
#endif
