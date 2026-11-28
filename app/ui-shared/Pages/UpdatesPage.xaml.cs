#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class UpdatesPage : UserControl, IPage
{
    public UpdatesPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { }
}
#endif
