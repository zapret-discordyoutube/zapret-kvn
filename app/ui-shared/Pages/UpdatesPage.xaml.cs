#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Pages;

/// The updates tab: the big icon turns (two circular arrows) while the check or the download runs, and the card pops a little when the answer arrives.
public partial class UpdatesPage : UserControl, IPage
{
    RotateTransform? _turn;
    public UpdatesPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
        _turn = new RotateTransform(); StateIcon.RenderTransform = _turn;
        vm.Updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UpdateVM.Busy)) return;
            if (vm.Updates.Busy) Anim.Run(_turn, "Angle", 0, 360, 1100, loop: true, ease: false);
            else { Anim.Stop(_turn, "Angle", 0); var st = new ScaleTransform(); CardHero.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5); CardHero.RenderTransform = st; Anim.Run(st, "ScaleX", 1, 1.015, 180, reverse: true); Anim.Run(st, "ScaleY", 1, 1.015, 180, reverse: true); }
        };
    }
}
#endif
