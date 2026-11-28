#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class BypassPage : UserControl, IPage
{
    public BypassPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { Editor.SaveRequested += () => vm.Routing.SaveBypassCmd.Execute(null); }
}
#endif
