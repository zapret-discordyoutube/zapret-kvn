using System.Diagnostics; using System.Net;
using Kvn.Cores; using Kvn.Services; using Xunit;
namespace Kvn.Tests;

/// Issue 16 (2026-12-17): «after the AmneziaWG server came back the app says Connected and the browser shows the address of my provider». The REAL key and server, the machine in TUN mode, the way to the server closed by a rule of the
/// Windows firewall for two minutes and opened again, as the person did it. Only the kind of the outer address is said (own, VPN, no answer), never the address.
[Collection("RealCores")]
public class AwgOutageTunTests
{
    const string Rule = "kvn-test-awg-cut";
    static void Netsh(string args) { using var p = Process.Start(new ProcessStartInfo("netsh", "advfirewall firewall " + args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
    /// Pages of Cloudflare that name the caller's address: the servers of the service refuse the sites «what is my address».
    static readonly string[] Pages = { "http://cp.cloudflare.com/cdn-cgi/trace", "https://www.cloudflare.com/cdn-cgi/trace", "http://example.com/cdn-cgi/trace" };
    static async Task<string> OuterAsync(int n)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(6) };   // a new connection every time, no proxy: only the adapter can carry it
        try { return (await http.GetStringAsync(Pages[n % Pages.Length])).Split('\n').FirstOrDefault(l => l.StartsWith("ip="))?[3..].Trim() ?? ""; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return ""; }
    }

    [RealTunFact]
    public async Task Nothing_goes_past_the_VPN_while_an_AmneziaWG_server_is_away_and_after_it_comes_back()
    {
        var own = new HashSet<string>(); for (int i = 0; i < Pages.Length; i++) if (await OuterAsync(i) is { Length: > 0 } a) own.Add(a); Assert.NotEmpty(own);
        var d = Path.Combine(Path.GetTempPath(), "kvn-awgtun-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(RealData.Text("awg.conf")); lib.Select(server.Id);
        var address = IPAddress.TryParse(server.Server, out var ip) ? ip : (await Dns.GetHostAddressesAsync(server.Server)).First(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings(AutoSwitch: true));
        var log = new List<string>(); var clock = Stopwatch.StartNew(); void Note(string s) { lock (log) log.Add($"{clock.Elapsed.TotalSeconds:0} {s}"); }
        sup.Log += l => { if (l.Contains("молчит") || l.Contains("снова отвечает") || l.Contains("оставлена")) Note(l.Replace(server.Name, "NAME").Replace(server.Server, "SERVER") is { Length: > 110 } c ? c[..110] : l.Replace(server.Name, "NAME").Replace(server.Server, "SERVER")); };
        string Kind(string a) => a.Length == 0 ? "нет ответа" : own.Contains(a) ? "СВОЙ" : "vpn";
        async Task<List<string>> WatchAsync(string phase, TimeSpan time, Func<string, bool>? until = null)
        {
            var seen = new List<string>(); var t = Stopwatch.StartNew(); int n = 0;
            while (t.Elapsed < time) { var k = Kind(await OuterAsync(n++)); seen.Add(k); if (until?.Invoke(k) == true) break; await Task.Delay(1500); }
            Note($"{phase}: " + string.Join(", ", seen.GroupBy(x => x).Select(g => $"{g.Key} {g.Count()}"))); return seen;
        }
        List<string> before, away, back, after; bool on;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); await sup.ConnectAsync(server, TunnelMode.Tun, manual: true, ct: cts.Token);
            before = await WatchAsync("работает", TimeSpan.FromSeconds(65));   // past the first minute of a new line
            Netsh($"add rule name={Rule} dir=out action=block remoteip={address}");
            away = await WatchAsync("сервер закрыт", TimeSpan.FromSeconds(120));
            Netsh($"delete rule name={Rule}");
            back = await WatchAsync("сервер открыт", TimeSpan.FromSeconds(90), k => k == "vpn");
            after = await WatchAsync("после возврата", TimeSpan.FromSeconds(45)); on = svc.State == LinkState.On;
        }
        finally { Netsh($"delete rule name={Rule}"); await sup.DisconnectAsync(); File.WriteAllLines(Path.Combine(Path.GetTempPath(), "kvn-awg-outage.log"), log); }
        var told = string.Join(" | ", log);
        Assert.True(before.Count(x => x == "vpn") >= 5, "the VPN carries the machine first: " + told); Assert.True(away.Skip(3).All(x => x != "vpn"), "the rule did not close the way: " + told);
        Assert.True(before.Concat(away).Concat(back).Concat(after).All(x => x != "СВОЙ"), "a request went past the VPN: " + told);
        Assert.True(back.Last() == "vpn" && on, "the VPN did not come back: " + told); Assert.True(after.Count(x => x == "vpn") > after.Count / 2, "the VPN is not steady after the return: " + told);
    }
}
