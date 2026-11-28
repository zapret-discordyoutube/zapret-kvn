#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class RulesPage : UserControl, IPage
{
    public RulesPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { }
}
#endif
