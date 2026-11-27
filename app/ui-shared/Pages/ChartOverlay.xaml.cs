#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ChartOverlay : UserControl
{
    public ChartOverlay() { InitializeComponent(); IsTabStop = true; }
    public void Attach(MainVM vm) { Chart.Attach(vm); }
    public void HoverAt(double f) => Chart.ShowHoverAt(f);
}
#endif
