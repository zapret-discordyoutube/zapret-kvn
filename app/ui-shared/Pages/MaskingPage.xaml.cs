#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class MaskingPage : UserControl, IPage
{
    public MaskingPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { }
}
#endif
