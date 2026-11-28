#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
namespace Kvn.Ui.Pages;

/// The tab with the list of presets for sites: a double click or the right button opens the editor page of the preset.
public partial class ZapretPresetsPage : UserControl, IPage
{
    public ZapretPresetsPage() { InitializeComponent(); }
    public void Attach(MainVM vm)
    {
        PresetList.DoubleTapped += (_, _) => { if (vm.Zapret.HasSelected) vm.Zapret.EditCmd.Execute(null); };
        PresetList.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as Microsoft.UI.Xaml.FrameworkElement)?.DataContext is { } row && vm.Zapret.Presets.Contains(row)) PresetList.SelectedItem = row;
            var menu = new MenuFlyout();
            var edit = new MenuFlyoutItem { Text = "Править", Icon = new FontIcon { Glyph = "\uE70F" }, IsEnabled = vm.Zapret.HasSelected }; edit.Click += (_, _) => vm.Zapret.EditCmd.Execute(null);
            var add = new MenuFlyoutItem { Text = "Новый пресет", Icon = new FontIcon { Glyph = "\uE710" } }; add.Click += (_, _) => vm.Zapret.NewCmd.Execute(null);
            var del = new MenuFlyoutItem { Text = "Удалить", Icon = new FontIcon { Glyph = "\uE74D" }, IsEnabled = vm.Zapret.HasSelected }; del.Click += (_, _) => vm.Zapret.DeleteCmd.Execute(null);
            menu.Items.Add(edit); menu.Items.Add(add); menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(del); menu.ShowAt(PresetList, e.GetPosition(PresetList));
        };
    }
}
#endif
