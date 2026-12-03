using Kvn.Services;
using Microsoft.Win32;
using Xunit;
namespace Kvn.Tests;

/// The Windows system proxy is per user and every HttpClient with the default handler follows it: these tests run alone, never beside another test.
[CollectionDefinition("SystemProxy", DisableParallelization = true)]
public sealed class SystemProxyCollection { }

/// Field report 2026-12-03: "after the VPN is off nothing opens until I switch the system proxy off by hand". Proven on the REAL registry of this Windows user: the values the user has are taken as they are,
/// the app's own steps are run, and the user's values must come back exactly. Whatever happens, the original values are put back at the end.
[Collection("SystemProxy")]
public class SystemProxyTests
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    sealed class Sandbox : IDisposable
    {
        public readonly ProxyValues Original = SystemProxy.Read(); public readonly string Marker = Path.Combine(Path.GetTempPath(), "kvn-proxy-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        public void Dispose()
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key, true);
            if (Original.ProxyServer is null) k.DeleteValue("ProxyServer", false); else k.SetValue("ProxyServer", Original.ProxyServer);
            if (Original.ProxyOverride is null) k.DeleteValue("ProxyOverride", false); else k.SetValue("ProxyOverride", Original.ProxyOverride);
            k.SetValue("ProxyEnable", Original.ProxyEnable, RegistryValueKind.DWord);
            try { File.Delete(Marker); } catch (IOException) { }
        }
    }

    [Fact]
    public void A_second_connect_on_another_port_is_still_ours_and_the_disconnect_brings_the_users_values_back()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox(); var proxy = new SystemProxy(box.Marker);
        proxy.Enable("127.0.0.1", 1391);
        Assert.Equal(new ProxyValues(1, "127.0.0.1:1391", ProxyPlan.Bypass), SystemProxy.Read());
        proxy.Enable("127.0.0.1", 1393);   // a reconnect whose port moved on by 2 (1391 still busy), without a release in between: 0.9.2-0.9.11 kept only 1391 as ours
        Assert.Equal("127.0.0.1:1393", SystemProxy.Read().ProxyServer);
        Assert.Equal(ProxyReleaseOutcome.Restored, proxy.Restore());
        Assert.Equal(box.Original, SystemProxy.Read());
        Assert.False(File.Exists(box.Marker));
    }

    [Fact]
    public void A_run_that_ended_without_releasing_is_repaired_by_the_next_start()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox();
        new SystemProxy(box.Marker).Enable("127.0.0.1", 1391);   // the app is killed here (crash, Task Manager, power off)
        Assert.Equal(ProxyReleaseOutcome.Restored, new SystemProxy(box.Marker).Restore());   // the next start: a new process, only the marker on the disk
        Assert.Equal(box.Original, SystemProxy.Read());
        Assert.Equal(ProxyReleaseOutcome.NothingToDo, new SystemProxy(box.Marker).Restore());   // and nothing more to do after that
    }

    [Fact]
    public void A_proxy_the_user_set_while_connected_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox(); var proxy = new SystemProxy(box.Marker);
        proxy.Enable("127.0.0.1", 1391);
        using (var k = Registry.CurrentUser.CreateSubKey(Key, true)) { k.SetValue("ProxyServer", "192.168.1.1:3128"); }   // the user (or a corporate tool) points the proxy elsewhere
        Assert.Equal(ProxyReleaseOutcome.LeftUserValue, proxy.Restore());
        Assert.Equal("192.168.1.1:3128", SystemProxy.Read().ProxyServer);
        Assert.False(File.Exists(box.Marker));
    }

    [Fact]
    public void The_backup_file_of_0_9_11_is_read_and_its_proxy_given_back()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox();
        using (var k = Registry.CurrentUser.CreateSubKey(Key, true)) { k.SetValue("ProxyServer", "127.0.0.1:1391"); k.SetValue("ProxyEnable", 1, RegistryValueKind.DWord); }
        File.WriteAllText(box.Marker, System.Text.Json.JsonSerializer.Serialize(new { ProxyEnable = box.Original.ProxyEnable, ProxyServer = box.Original.ProxyServer, ProxyOverride = box.Original.ProxyOverride, Ours = "127.0.0.1:1391" }));   // the exact shape 0.9.2-0.9.11 wrote
        Assert.Equal(ProxyReleaseOutcome.Restored, new SystemProxy(box.Marker).Restore());
        Assert.Equal(box.Original, SystemProxy.Read());
    }
}
