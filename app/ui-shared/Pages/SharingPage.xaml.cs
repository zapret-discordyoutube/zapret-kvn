#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;

/// «Кто подключается»: the page reads the ready snapshot from memory every two seconds while it is on the screen (the sharing itself needs no window).
public partial class SharingPage : UserControl, IPage
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) }; MainVM? _vm;
    public SharingPage() { InitializeComponent(); _timer.Tick += (_, _) => _vm?.Sharing.Refresh(); Loaded += (_, _) => { _vm?.Sharing.Refresh(); _timer.Start(); }; Unloaded += (_, _) => _timer.Stop(); }
    public void Attach(MainVM vm) { _vm = vm; }
}
#endif
