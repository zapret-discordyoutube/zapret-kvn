#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Pages;

/// The diagnostics tab: the first time it opens, the checks start by themselves (they take a moment now); the big icon turns while they run and pops when they are done.
public partial class DiagnosticsPage : UserControl, IPage
{
    bool _started; RotateTransform? _turn;
    public DiagnosticsPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
        _turn = new RotateTransform(); StateIcon.RenderTransform = _turn;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MainVM.DiagRunning)) return;
            if (vm.DiagRunning) Anim.Run(_turn, "Angle", 0, 360, 1100, loop: true, ease: false, on: StateIcon);
            else { Anim.Stop(_turn, "Angle", 0); var st = new ScaleTransform(); CardState.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5); CardState.RenderTransform = st; Anim.Run(st, "ScaleX", 1, 1.02, 180, reverse: true); Anim.Run(st, "ScaleY", 1, 1.02, 180, reverse: true); }
        };
        Loaded += (_, _) => { if (_started) return; _started = true; vm.RunDiagCmd.Execute(null); };
    }
}
#endif
