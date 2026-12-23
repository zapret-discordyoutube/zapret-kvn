using System.Net;
using Kvn.Cores;
using Kvn.Services;
using Microsoft.Win32;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-06: «I'm turning off the system proxy, but for some reason the mode stays enabled». The switch is only Windows' own proxy setting, so while a proxy-mode tunnel is up it must
/// change Windows at once, without a reconnect, and the tunnel must keep working. REAL: a real server of the test subscription through the real cores, the real HKCU proxy values (restored afterwards).
[Collection("SystemProxy")]
public class SystemProxyLiveTests
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    [RealCoreFact]
    public async Task The_system_proxy_switch_changes_Windows_at_once_while_connected_and_the_tunnel_keeps_working()
    {
        var original = SystemProxy.Read();
        var d = Path.Combine(Path.GetTempPath(), "kvn-sysproxy-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir };
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        try
        {
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("t", srv.Url);
            var live = RealLine.Vless(); var server = lib.State.Servers.Where(x => Kvn.Domain.ProtocolOwner.Of(x.ToImported().Info) == Kvn.Domain.ProtocolCore.Xray && x.Server == live.Server && x.Port == live.Port).OrderByDescending(x => x.Name == live.Name).First();   // the one that answers now, not the first
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = true, SystemProxyEnabled = true, PoolProvider = () => lib.State.Servers };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State);
            var on = SystemProxy.Read(); Assert.Equal(1, on.ProxyEnable); Assert.StartsWith("127.0.0.1:", on.ProxyServer);

            // the line answers BEFORE the switch, so a failure after it is the switch's (a first connection to the test servers is silent now and then, see RealLine)
            bool answers = false; for (int i = 0; i < 4 && !answers; i++) using (var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(12) }) answers = await XrayPoolTests.Fetch(http, "before-off" + i, 12);
            Assert.True(answers, "the test server did not answer 4 times: this says nothing about what the test checks");

            svc.SystemProxyEnabled = false; await svc.ApplySystemProxyLiveAsync(false);
            var off = SystemProxy.Read(); Assert.Equal((original.ProxyEnable, original.ProxyServer), (off.ProxyEnable, off.ProxyServer));   // Windows is back to the person's own values, now
            Assert.Equal(LinkState.On, svc.State);
            using (var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) })
                Assert.True(await XrayPoolTests.Fetch(http, "after-off", 25), "the tunnel stopped working when only the Windows proxy was switched off");

            svc.SystemProxyEnabled = true; await svc.ApplySystemProxyLiveAsync(true);
            var again = SystemProxy.Read(); Assert.Equal(1, again.ProxyEnable); Assert.Equal(on.ProxyServer, again.ProxyServer);   // and back on, at the same port, without a reconnect

            await svc.DisconnectAsync();
            var after = SystemProxy.Read(); Assert.Equal((original.ProxyEnable, original.ProxyServer), (after.ProxyEnable, after.ProxyServer));
        }
        finally
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Key, true))
            {
                if (original.ProxyServer is null) k.DeleteValue("ProxyServer", false); else k.SetValue("ProxyServer", original.ProxyServer);
                if (original.ProxyOverride is null) k.DeleteValue("ProxyOverride", false); else k.SetValue("ProxyOverride", original.ProxyOverride);
                k.SetValue("ProxyEnable", original.ProxyEnable, RegistryValueKind.DWord);
            }
            try { Directory.Delete(d, true); } catch (IOException) { }
        }
    }
}
