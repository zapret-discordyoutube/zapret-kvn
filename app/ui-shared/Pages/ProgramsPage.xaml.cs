#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ProgramsPage : UserControl, IPage
{
    public ProgramsPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { vm.Programs.SetPageShown(true); }
}
#endif
