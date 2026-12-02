#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Pages;

/// «Настройки»: the rows are in the template; the accent colour row opens the colour picker (spectrum, hex, red/green/blue) and writes `Cfg.AccentHex`; the window applies it (`MainWindow.ApplyAccent`).
public partial class SettingsPage : UserControl, IPage
{
    public SettingsPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
        void Swatch() { AccentSwatch.Background = new SolidColorBrush(Kvn.Ui.AccentColors.Parse(vm.Cfg.AccentHex)); }
        Swatch(); vm.Cfg.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Settings.AccentHex)) Swatch(); };
        AccentBtn.Click += (_, _) =>
        {
            var picker = new ColorPicker { Color = Kvn.Ui.AccentColors.Parse(vm.Cfg.AccentHex), IsAlphaEnabled = false, IsHexInputVisible = true, IsColorSliderVisible = true, IsColorChannelTextInputVisible = true, IsMoreButtonVisible = false, MinWidth = 330 };
            picker.ColorChanged += (_, e) => vm.Cfg.AccentHex = $"#{e.NewColor.R:X2}{e.NewColor.G:X2}{e.NewColor.B:X2}";
            new Flyout { Content = picker, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight }.ShowAt(AccentBtn);
        };
    }
}
#endif
