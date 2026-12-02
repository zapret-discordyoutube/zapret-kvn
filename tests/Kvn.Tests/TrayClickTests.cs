using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// A left click on the tray icon: a shown window goes to the tray, a hidden or minimized one comes back (owner 2026-12-02).
public class TrayClickTests
{
    [Fact]
    public void A_click_toggles_between_hidden_and_shown_and_restores_a_minimized_window()
    {
        Assert.Equal(TrayClickAction.Hide, TrayClick.Decide(windowVisible: true, minimized: false));
        Assert.Equal(TrayClickAction.Show, TrayClick.Decide(windowVisible: false, minimized: false));
        Assert.Equal(TrayClickAction.RestoreAndShow, TrayClick.Decide(windowVisible: true, minimized: true));   // a minimized window is on the taskbar, not on screen: the click brings it back
        Assert.Equal(TrayClickAction.Show, TrayClick.Decide(windowVisible: false, minimized: true));
        // two clicks in a row return to where they started
        var shown = true; for (int i = 0; i < 2; i++) shown = TrayClick.Decide(shown, false) == TrayClickAction.Show ? true : false;
        Assert.True(shown);
    }
}
