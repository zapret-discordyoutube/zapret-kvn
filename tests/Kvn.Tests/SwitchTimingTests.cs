using System.Diagnostics; using System.Net; using Kvn.Services; using Kvn.Import; using Xunit;
namespace Kvn.Tests;

/// How long switching between REAL servers takes, by the pair of cores (opt-in: KVN_SWITCH_TIMING=1). The real servers of the test person (VLESS, Hysteria2) and the real Naive key; the real cores. For every switch: whether it was done hot, the time of the stop, of the start and of the
/// first page through the new server. The numbers go to `%TEMP%\kvn-switch-timing.log`. Written because the owner (2026-11-29) asked to speed up switching, and speeding up starts with measuring what costs what.
[Collection("RealCores")]
public class SwitchTimingTests
{
    [RealCoreFact]
    public async Task Switching_between_real_servers_is_timed_by_pair()
    {
        if (Environment.GetEnvironmentVariable("KVN_SWITCH_TIMING") != "1") return;
        var paths = ServicesTests_TempPaths(); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        using (var s1 = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("v", s1.Url);
        using (var s2 = new RealBodyServer(RealData.Body("hysteria2"))) await lib.AddSubscriptionAsync("h", s2.Url);
        if (RealCoreTests.NaiveKeyFile is { } nk) lib.AddLink(File.ReadAllText(nk).Trim());
        var vless = lib.State.Servers.Where(s => s.Scheme == "vless").Take(2).ToList(); var hy = lib.State.Servers.First(s => s.Scheme is "hysteria2" or "hy2"); var naive = lib.State.Servers.FirstOrDefault(s => s.Scheme == "naive");
        var order = new List<(string Name, Kvn.Services.StoredServer Server)> { ("vless-A", vless[0]), ("vless-B", vless[1]), ("hysteria2", hy) }; if (naive is not null) { order.Add(("naive", naive)); order.Add(("vless-A", vless[0])); order.Add(("naive", naive)); order.Add(("hysteria2", hy)); }
        var log = Path.Combine(Path.GetTempPath(), "kvn-switch-timing.log"); File.WriteAllText(log, $"switch timing {DateTime.Now:s}{Environment.NewLine}");
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var sw0 = Stopwatch.StartNew(); await svc.ConnectAsync(order[0].Server, TunnelMode.Proxy, cts.Token); File.AppendAllText(log, $"first connect to {order[0].Name}: {sw0.ElapsedMilliseconds} ms{Environment.NewLine}");
        string prev = order[0].Name;
        foreach (var (name, server) in order.Skip(1))
        {
            var sw = Stopwatch.StartNew(); bool hot = await svc.TrySwitchAsync(server, cts.Token); long stop = 0, start = 0;
            if (!hot)
            {
                await svc.DisconnectAsync(); stop = sw.ElapsedMilliseconds;
                try { await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); }
                catch (Kvn.Cores.SessionException e) { File.AppendAllText(log, $"{prev} -> {name}: restart FAILED after {sw.ElapsedMilliseconds} ms (stop {stop}): {e.Message[..Math.Min(80, e.Message.Length)]}{Environment.NewLine}"); await svc.ConnectAsync(order[0].Server, TunnelMode.Proxy, cts.Token); prev = order[0].Name; continue; }
                start = sw.ElapsedMilliseconds - stop;
            }
            long up = sw.ElapsedMilliseconds; string page = "no page";
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(20) };
            try { var body = await http.GetStringAsync("http://example.com/", cts.Token); page = body.Contains("Example Domain") ? "ok" : "wrong body"; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { page = "failed: " + e.GetType().Name; }
            File.AppendAllText(log, $"{prev} -> {name}: {(hot ? "HOT" : "restart")} total {sw.ElapsedMilliseconds} ms (stop {stop}, start {start}, up at {up}), first page {sw.ElapsedMilliseconds - up} ms, {page}{Environment.NewLine}"); prev = name;
        }
        await svc.DisconnectAsync();
    }

    static Kvn.Services.AppPaths ServicesTests_TempPaths() { var d = Path.Combine(Path.GetTempPath(), "kvn-switch-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return new Kvn.Services.AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; }
}
