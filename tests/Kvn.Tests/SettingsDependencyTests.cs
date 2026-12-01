using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// Settings that only matter when another switch is on are hidden while it is off (owner 2026-12-01, "otherwise it is hard to understand and there is a lot of clutter"). The rules for a dead server need BOTH the reconnect switch and the server-change switch.
public class SettingsDependencyTests
{
    [Fact]
    public void Reconnect_rules_follow_the_reconnect_switch()
    {
        var s = new Settings { AutoReconnect = false };
        Assert.False(s.ShowReconnectRules); Assert.False(s.ShowDeadServerRules);
        s.AutoReconnect = true; Assert.True(s.ShowReconnectRules);
    }

    [Fact]
    public void Dead_server_rules_need_both_switches_and_the_change_raises_the_property()
    {
        var s = new Settings { AutoReconnect = true, AutoSwitch = false };
        Assert.False(s.ShowDeadServerRules);
        var raised = new List<string>(); s.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
        s.AutoSwitch = true;
        Assert.True(s.ShowDeadServerRules); Assert.Contains(nameof(Settings.ShowDeadServerRules), raised);
        s.AutoReconnect = false; Assert.False(s.ShowDeadServerRules); Assert.Contains(nameof(Settings.ShowReconnectRules), raised);
    }
}
