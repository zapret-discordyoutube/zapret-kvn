#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ZapretPage : UserControl, IPage
{
    public ZapretPage() { InitializeComponent(); }
    public void Attach(MainVM vm) { Overflow.Attach(MoreBtn, ("Импорт пресета…", "\uE896", vm.ImportPresetCmd)); }
}
#endif
