#if !WPF
using System.Windows.Input;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui;
/// "..." menu: keeps pages to at most two visible actions. Built in code so the commands bind to the view-model directly.
public static class Overflow
{
    public static void Attach(Button b, params (string Text, string Glyph, ICommand Cmd)[] items)
    {
        var f = new MenuFlyout();
        foreach (var (text, glyph, cmd) in items) f.Items.Add(new MenuFlyoutItem { Text = text, Command = cmd, Icon = new FontIcon { Glyph = glyph } });
        b.Flyout = f;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, "Ещё");
    }
}
#endif
