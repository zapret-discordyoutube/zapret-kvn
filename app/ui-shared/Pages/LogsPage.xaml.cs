using Kvn.Core;
#if WPF
using System.Windows.Controls;
#else
using Microsoft.UI.Xaml.Controls;
#endif
namespace Kvn.Ui.Pages;
public partial class LogsPage : UserControl, IPage
{
    public LogsPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
#if !WPF
        // the list scrolls to its last line at most five times a second, not once per line: a core that speaks hundreds of lines a second must not make the page scroll (and re-measure) for each of them
        var timer = DispatcherQueue.CreateTimer(); timer.Interval = TimeSpan.FromMilliseconds(200); bool dirty = false;
        timer.Tick += (_, _) => { timer.Stop(); if (dirty && vm.LogVisible.Count > 0) LogList.ScrollIntoView(vm.LogVisible[^1]); dirty = false; };
        ((System.Collections.Specialized.INotifyCollectionChanged)vm.LogVisible).CollectionChanged += (_, _) => { dirty = true; if (!timer.IsRunning) timer.Start(); };
#else
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainVM.LogVisible) && vm.LogVisible.Count > 0) LogList.ScrollIntoView(vm.LogVisible[^1]); };
#endif
    }
}
