#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class CheckPage : UserControl, IPage
{
    public CheckPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { }
}
#endif
