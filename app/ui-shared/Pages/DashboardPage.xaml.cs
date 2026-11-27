#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Pages;

public partial class DashboardPage : UserControl, IPage
{
    MainVM? _vm;
    public bool OwnEntrance => true;
    public DashboardPage()
    {
        InitializeComponent();
        var cards = new FrameworkElement[] { CardScene, CardOrb, CardSpeed, CardPing, CardUp, CardTraf, CardQuick, CardTop, CardLog };
        for (int i = 0; i < cards.Length; i++) Anim.SlideIn(cards[i], 70 * i, 22, 420);
    }
    public void ExpandDiag() { DiagExpander.IsExpanded = true; }
    public void Attach(MainVM vm)
    {
        _vm = vm; Scene.Attach(vm); MiniChart.Attach(vm); CardSpeed.Tapped += (_, _) => vm.OpenChartCmd.Execute(null);
    }
}
#endif
