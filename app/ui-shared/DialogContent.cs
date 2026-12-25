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
        SubSettingsVM => new Dialogs.SubSettingsDialog { DataContext = vm },
        PresetEditVM => new Dialogs.PresetDialog { DataContext = vm },
        StrategyPickVM => new Dialogs.StrategyDialog { DataContext = vm },
        SimpleRuleVM => new Dialogs.SimpleRuleDialog { DataContext = vm },
        MaskingCustomVM => new Dialogs.MaskingCustomDialog { DataContext = vm },
        MaskingTuneVM => new Dialogs.MaskingTuneDialog { DataContext = vm },
        AppPickVM => new Dialogs.AppPickDialog { DataContext = vm },
        ServicePickVM => new Dialogs.ServicePickDialog { DataContext = vm },
        ServerPageVM => new Dialogs.ServerPageDialog { DataContext = vm },
        ComplaintVM => new Dialogs.ComplaintDialog { DataContext = vm },
        FindWorkingVM => new Dialogs.FindWorkingDialog { DataContext = vm },
        _ => throw new ArgumentException("no dialog for " + vm.GetType().Name),
    };
}
