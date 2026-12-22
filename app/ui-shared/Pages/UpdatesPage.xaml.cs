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
        var shine = new TranslateTransform(); BarShine.RenderTransform = shine; var sweep = new TranslateTransform(); BarHost.RenderTransform = sweep; double shownWidth = 0;
        // The bar: a thick rounded track, a gradient fill that grows with the real progress (smoothly), a shine that runs along it while the work lasts, and a bouncing stretch while the size is still unknown.
        void Bar()
        {
            double w = BarTrack.ActualWidth - 2; if (w <= 0) return; var u = vm.Updates;
            if (u.Progress <= 0.001) { BarHost.Width = Math.Max(60, w * 0.24); shownWidth = BarHost.Width; Anim.Run(sweep, "X", 0, w - BarHost.Width, 1500, loop: true, reverse: true, on: BarHost); return; }
            Anim.Stop(sweep, "X", 0); double target = Math.Max(20, w * Math.Min(1, u.Progress)); Anim.Run(BarHost, "Width", shownWidth, target, 320); shownWidth = target;
        }
        BarTrack.SizeChanged += (_, _) => { if (vm.Updates.Busy) Bar(); };
        BarHost.SizeChanged += (_, e) => BarHost.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };   // the shine never leaves the filled part
        vm.Updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdateVM.Progress) && vm.Updates.Busy) { Bar(); return; }
            if (e.PropertyName == nameof(UpdateVM.FunnyLine)) { Anim.Run(FunnyText, "Opacity", 0, 1, 520); return; }
            if (e.PropertyName != nameof(UpdateVM.Busy)) return;
            if (vm.Updates.Busy) { shownWidth = 0; Bar(); Anim.Run(shine, "X", -100, Math.Max(300, BarTrack.ActualWidth), 1600, loop: true, ease: false, on: BarShine); }
            else { Anim.Stop(shine, "X", 0); Anim.Stop(sweep, "X", 0); }
            if (vm.Updates.Busy) Anim.Run(_turn, "Angle", 0, 360, 1100, loop: true, ease: false, on: StateIcon);
            else { Anim.Stop(_turn, "Angle", 0); var st = new ScaleTransform(); CardHero.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5); CardHero.RenderTransform = st; Anim.Run(st, "ScaleX", 1, 1.015, 180, reverse: true); Anim.Run(st, "ScaleY", 1, 1.015, 180, reverse: true); }
        };
    }
}
#endif
