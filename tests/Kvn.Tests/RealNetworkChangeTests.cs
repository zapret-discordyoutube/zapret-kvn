using System.Diagnostics; using System.Net;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The network of the PC changes under a running connection (owner 2026-12-31: a live connection is never cut by the program). Real servers, real cores, two real ways out: the run is given a network of its own with the cards k0 and k1
/// (`kvn-work/fakeudp/netchange.sh`, root), the test moves them with `ip`. Opt-in: KVN_TEST_NETCHANGE=1, KVN_TEST_NAIVE_KEY = a file with one key.
public class RealNetworkChangeTests
{
    sealed class NetFactAttribute : TheoryAttribute { public NetFactAttribute() { if (Environment.GetEnvironmentVariable("KVN_TEST_NETCHANGE") != "1") Skip = "opt-in: a network of its own with two ways out"; } }

    static readonly string Net = Environment.GetEnvironmentVariable("KVN_NET_BASE") ?? "10.66";   // several runs at once, each in a network of its own
    static void Ip(string args) { args = args.Replace("10.66", Net); using var p = Process.Start(new ProcessStartInfo("/bin/sh", new[] { "-c", args }) { RedirectStandardError = true, RedirectStandardOutput = true })!; var err = p.StandardError.ReadToEnd(); p.WaitForExit(); Assert.True(p.ExitCode == 0, args + ": " + err); }
    static void OnlyK1() => Ip("ip link set k0 down; ip addr flush dev k0; ip link set k1 up; ip addr replace 10.66.2.2/24 dev k1; ip route replace default via 10.66.2.1 dev k1");
    /// A second card comes up, before the first one in the list, and does not lead anywhere by default: a virtual card, a dock.
    static void K0Beside() => Ip("ip link set k0 up; ip addr replace 10.66.1.2/24 dev k0; ip route replace default via 10.66.1.1 dev k0 metric 500");
    /// The card in use goes away. Windows ends the connections of an address that is gone; Linux leaves them, so they are ended here.
    static void K1Gone() => Ip("ip link set k1 down; ss -K src 10.66.2.2 > /dev/null 2>&1; true");
    static void K1Beside() => Ip("ip link set k1 up; ip addr replace 10.66.2.2/24 dev k1; ip route replace default via 10.66.2.1 dev k1 metric 900");
    static void K0Gone() => Ip("ip link set k0 down; ss -K src 10.66.1.2 > /dev/null 2>&1; true");

    static async Task<bool> PageAsync(int port, TimeSpan limit) { try { using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{port}") }) { Timeout = limit }; return (await http.GetAsync("http://www.gstatic.com/generate_204")).StatusCode == HttpStatusCode.NoContent; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; } }

    [NetFact]
    [InlineData("vless", true)] [InlineData("vless", false)] [InlineData("hy", true)] [InlineData("hy", false)] [InlineData("naive", true)] [InlineData("naive", false)]
    public async Task A_change_of_the_network(string kind, bool keeps)
    {
        OnlyK1(); var d = Path.Combine(Path.GetTempPath(), "kvn-net-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await SupervisorTests.RealLibraryAsync(paths.StateFile);
        var server = kind == "naive" ? lib.AddLink(File.ReadAllText(Environment.GetEnvironmentVariable("KVN_TEST_NAIVE_KEY")!).Trim()) : lib.State.Servers.First(s => s.Scheme.StartsWith(kind));
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings(AutoSwitch: false)) { NetworkPoll = TimeSpan.FromSeconds(1) }; if (!keeps) sup.NetworkKeepWait = TimeSpan.Zero; var clock = Stopwatch.StartNew(); sup.Log += l => lines.Enqueue($"{clock.Elapsed.TotalSeconds:0.0} {l}");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(240)); await sup.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token); Assert.True(await PageAsync(svc.HttpPort, TimeSpan.FromSeconds(20)), string.Join("\n", lines)); await Task.Delay(3000, cts.Token);

        // a download at about 250 KB/s, as a video
        long got = 0; string end = ""; var last = Stopwatch.StartNew(); double gap = 0;
        var load = Task.Run(async () =>
        {
            try
            {
                using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }); using var body = await http.GetStreamAsync("http://dl.google.com/android/repository/commandlinetools-linux-11076708_latest.zip", cts.Token); var b = new byte[25_000];
                while (true) { int n = await body.ReadAsync(b, cts.Token); if (n == 0) { end = "the end of the file"; return; } got += n; gap = Math.Max(gap, last.Elapsed.TotalSeconds); last.Restart(); await Task.Delay(100, cts.Token); }
            }
            catch (Exception e) { end = e.GetType().Name; }
        });
        await Task.Delay(3000, cts.Token); int attempt = svc.AttemptNumber; var at = clock.Elapsed.TotalSeconds;

        K0Beside(); await Task.Delay(25_000, cts.Token); bool beside = end.Length == 0 && last.Elapsed.TotalSeconds < 2; int startsBeside = svc.AttemptNumber - attempt; var wide = gap; attempt = svc.AttemptNumber;
        K1Gone(); var moved = Stopwatch.StartNew(); while (!await PageAsync(svc.HttpPort, TimeSpan.FromSeconds(1))) { Assert.True(moved.Elapsed < TimeSpan.FromSeconds(60), "no page on the other network\n" + string.Join("\n", lines)); await Task.Delay(100, cts.Token); }
        var page = moved.Elapsed.TotalSeconds; await Task.Delay(8000, cts.Token); int startsMoved = svc.AttemptNumber - attempt;
        // the program counts the first card of the list as the network: only now both the way and its name change at once (Wi-Fi to the cable)
        K1Beside(); await Task.Delay(4000, cts.Token); attempt = svc.AttemptNumber; K0Gone(); moved.Restart(); while (!await PageAsync(svc.HttpPort, TimeSpan.FromSeconds(1))) { Assert.True(moved.Elapsed < TimeSpan.FromSeconds(60), "no page after the real move\n" + string.Join("\n", lines)); await Task.Delay(100, cts.Token); }
        var other = moved.Elapsed.TotalSeconds; await Task.Delay(10_000, cts.Token); int startsOther = svc.AttemptNumber - attempt;
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-netchange.log"), $"{kind} keeps={keeps}: a card beside at {at:0.0} s: download {(beside ? "went on" : "CUT (" + end + ")")}, longest gap {wide:0.0} s, new starts {startsBeside} | the card gone: a page after {page:0.0} s, new starts {startsMoved} | another network: a page after {other:0.0} s, new starts {startsOther}\n" + string.Join("\n", lines.Where(l => l.Contains("[network]"))) + "\n");
        Assert.True(await PageAsync(svc.HttpPort, TimeSpan.FromSeconds(10)), "no page at the end");
        if (keeps) { Assert.True(beside, $"the download was cut though its network stayed: {end}\n" + string.Join("\n", lines)); Assert.Equal(0, startsBeside); } else Assert.True(startsBeside > 0, "the control run did not restart: the test sees no change of the network");
    }
}

/// The same on Windows under the TUN, where most people are: the program is told that the network is another one while the real one stays (as when a dock or a virtual card appears in front), an ordinary program downloads through the adapter.
/// What is proven here and not on Linux: our own adapter does not read as «another IPv6» or «another card», and a WireGuard helper bound to its card goes on too.
[Collection("RealCores")]
public class RealNetworkChangeTunTests
{
    [RealTunFact] public Task Vless_under_the_TUN() => GoesOn("vless");
    [RealTunFact] public Task Hysteria_under_the_TUN() => GoesOn("hy");
    [RealTunFact] public Task AmneziaWG_under_the_TUN() => GoesOn("awg");

    static async Task GoesOn(string kind)
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-nettun-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await SupervisorTests.RealLibraryAsync(paths.StateFile); var server = lib.State.Servers.First(s => kind == "awg" ? s.Scheme is "awg" or "wireguard" : s.Scheme.StartsWith(kind));
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var lines = new System.Collections.Concurrent.ConcurrentQueue<string>(); using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings(AutoSwitch: false)) { NetworkPoll = TimeSpan.FromSeconds(1) };
        sup.Log += l => { if (l.Contains("[network]")) lines.Enqueue(l); }; var real = sup.NetworkNow; string other = ""; sup.NetworkNow = () => real() is { Length: > 0 } now ? now + other : "";
        var file = Path.Combine(d, "load.bin"); long Size() { try { using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return f.Length; } catch (IOException) { return 0; } } string told = "";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(100)); Process? load = null;
        try
        {
            await sup.ConnectAsync(server, TunnelMode.Tun, ct: cts.Token); await Task.Delay(3000, cts.Token);
            load = Process.Start(new ProcessStartInfo("curl.exe", $"-s --noproxy * --limit-rate 300k -o \"{file}\" http://dl.google.com/android/repository/commandlinetools-linux-11076708_latest.zip") { UseShellExecute = false, CreateNoWindow = true })!;
            for (int i = 0; i < 100 && Size() < 600_000; i++) await Task.Delay(200, cts.Token); Assert.True(Size() >= 600_000, "the download did not begin"); int attempt = svc.AttemptNumber; bool follows = svc.FollowsNetwork;
            other = "+another"; await Task.Delay(9000, cts.Token); long a = Size(); await Task.Delay(6000, cts.Token); long b = Size(); bool went = !load.HasExited && b - a > 600_000;
            told = $"{kind}: follows {follows}, new starts {svc.AttemptNumber - attempt}, download {(went ? "went on" : "CUT")} ({(b - a) / 1024} KB in 6 s) | {string.Join(" | ", lines)}"; File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-nettun.log"), told + "\n");
            Assert.True(went, told); Assert.Equal(attempt, svc.AttemptNumber); Assert.Contains(lines, l => l.Contains("работает дальше без перезапуска"));
        }
        finally { try { load?.Kill(); } catch (InvalidOperationException) { } await sup.DisconnectAsync(); }
    }
}
