using Kvn.Core;
#if WPF
using System.Windows;
#else
using Microsoft.UI.Xaml;
#endif
namespace Kvn.Ui;
public static class DialogContent
{
    public static FrameworkElement For(object vm) => vm switch
    {
        AddServerVM => new Dialogs.AddServerDialog { DataContext = vm },
        SubVM => new Dialogs.SubDialog { DataContext = vm },
        RuleVM => new Dialogs.RuleDialog { DataContext = vm },
        TuneVM => new Dialogs.TuneDialog { DataContext = vm },
        PickServerVM => new Dialogs.PickServerDialog { DataContext = vm },
        _ => throw new ArgumentException("no dialog for " + vm.GetType().Name),
    };
}
