using System.Net;
using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Link;
using Xunit;
namespace Kvn.Tests;

/// Two whole programs on one machine: they pair over real TLS and one commands the other. The servers are the REAL ones of the test subscription; no VPN is raised (choosing a server while the VPN is off only chooses it).
[Xunit.Collection("KVN_SHOT_DATA")]
public class DeviceLinkAppTests
{
    static async Task Until(Func<bool> done, string what) { for (var c = System.Diagnostics.Stopwatch.StartNew(); c.Elapsed < TimeSpan.FromSeconds(60);) { if (done()) return; await Task.Delay(25); } Assert.Fail("не дождались: " + what); }
    static (MainVM Vm, string Data) Make() { var data = Path.Combine(Path.GetTempPath(), "kvn-link-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data); return (new MainVM(a => a(), persist: false), data); }

    [RealDataFact]
    public async Task One_program_sees_the_servers_of_the_other_and_changes_its_server()
    {
        var (home, homeData) = Make(); var (remote, remoteData) = Make();
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).Take(6).Select(x => x.node.Link).ToList(); home.Dialogs = new Yes(); Assert.True(await home.PasteAsync(string.Join("\n", links))); Assert.True(home.All.Count > 1);
            home.Devices.SetActive(true); remote.Devices.SetActive(true); await Until(() => home.DeviceHub is not null && remote.DeviceHub is not null, "каналы открыты");
            // in the tray nobody could compare the digits: a stranger is not answered. With the window open and ANOTHER page on it the pairing is shown (owner 2026-12-24: digits on the phone, none on the PC)
            home.Devices.SetActive(false); home.SetWindowVisible(false); Assert.False(home.DeviceHub!.Visible); home.SetWindowVisible(true); Assert.True(home.DeviceHub.Visible);
            await remote.DeviceHub!.PairAsync(new LinkFound(home.DeviceHub!.Id, "ПК", "windows", IPAddress.Loopback, home.DeviceHub.Port));
            await Until(() => home.Devices.Comparing && remote.Devices.Comparing, "цифры на обоих"); Assert.Matches("^[0-9]{3} [0-9]{3}$", home.Devices.PairDigits); Assert.Equal(home.Devices.PairDigits, remote.Devices.PairDigits);
            home.Devices.ConfirmCmd.Execute(null); Assert.False(home.Devices.PairUnanswered); remote.Devices.ConfirmCmd.Execute(null);
            await Until(() => remote.Devices.HasRemote && remote.Devices.Servers.Count == home.All.Count, "список серверов другого устройства");
            Assert.True(remote.Devices.RemoteAllowed); Assert.Equal("VPN выключен", remote.Devices.RemoteState);

            // the server that is chosen did not connect: the other device hears it, and only until another one is chosen (2026-12-25: «VPN выключен» was all the PC said about a dead server of the phone)
            home.CurrentServer ??= home.All[0]; home.PreviewFailure(home.CurrentServer.Name); await Until(() => remote.Devices.RemoteState == "VPN не подключился" && remote.Devices.RemoteSpeed.Length > 0, "сбой виден"); remote.Devices.Servers.First(s => !s.Current).Use.Execute(null); await Until(() => remote.Devices.RemoteState == "VPN выключен", "сбой был у другого сервера");

            // nothing of an answer gives away where a server is
            var raw = (await remote.DeviceHub.AskAsync(home.DeviceHub.Id, "servers.list"))!.ToJsonString() + (await remote.DeviceHub.AskAsync(home.DeviceHub.Id, "state.get"))!.ToJsonString();
            Assert.All(home.All, s => Assert.DoesNotContain("\"" + s.Address + "\"", raw)); Assert.DoesNotContain("://", raw);

            var other = remote.Devices.Servers.First(s => !s.Current); other.Use.Execute(null); await Until(() => home.CurrentServer?.StoredId == other.Id, "сервер сменился"); await Until(() => remote.Devices.Servers.Any(s => s.Current && s.Id == other.Id), "новость о смене");
            // the same pairing gives the internet: a login of its own, the same one when asked again; forgetting the device takes it back
            var login = (JsonObject)(await remote.DeviceHub.AskAsync(home.DeviceHub.Id, "share.login"))!; var mine = Assert.Single(home.Cfg.SharedPhones); Assert.Equal((mine.User, mine.Password, remote.DeviceHub.Id), (login.Text("user"), login.Text("password"), mine.Peer)); Assert.True(home.Share.On);
            await remote.DeviceHub.AskAsync(home.DeviceHub.Id, "share.login"); Assert.Single(home.Cfg.SharedPhones); Assert.False(home.HasPhones);
            home.Devices.Allow = false; await Until(() => remote.Devices.RemoteDenied, "запрет виден"); var refused = await Assert.ThrowsAsync<LinkRefusedException>(() => remote.DeviceHub.AskAsync(home.DeviceHub.Id, "vpn.on")); Assert.Equal("denied", refused.Code);
            home.Devices.Peers.Single().Forget.Execute(null); Assert.True(home.Devices.NoPeers); Assert.Empty(home.Cfg.SharedPhones); await Until(() => remote.Devices.Peers.All(p => !p.Online), "связь закрыта");
        }
        finally { home.Shutdown(); remote.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); foreach (var d in new[] { homeData, remoteData }) try { Directory.Delete(d, true); } catch (IOException) { } }
    }
    sealed class Yes : IDialogs { public Task<bool> Confirm(string t, string x, string o) => Task.FromResult(true); public Task<bool> Edit(string t, object v, string o) => Task.FromResult(true); public Task Details(DetailsVM v) => Task.CompletedTask; }
}
