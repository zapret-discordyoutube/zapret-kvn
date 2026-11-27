using System.Net;
using System.Net.Sockets;
using System.Text;
using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// A one-shot HTTP server that serves REAL recorded subscription bytes (the importer and the HTTP code path both run for real).
sealed class RealBodyServer : IDisposable
{
    readonly TcpListener _l = new(IPAddress.Loopback, 0); readonly Task _loop; public string Url => $"http://127.0.0.1:{((IPEndPoint)_l.LocalEndpoint).Port}/sub";
    public string? LastUserAgent { get; private set; }
    public RealBodyServer(byte[] body)
    {
        _l.Start();
        _loop = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c; try { c = await _l.AcceptTcpClientAsync(); } catch { return; }
                using (c)
                {
                    var s = c.GetStream(); var buf = new byte[8192]; int n = await s.ReadAsync(buf); var req = Encoding.ASCII.GetString(buf, 0, n);
                    LastUserAgent = req.Split("\r\n").FirstOrDefault(l => l.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase));
                    var head = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nsubscription-userinfo: upload=10; download=20; total=300; expire=1893456000\r\nprofile-title: Test%20Sub\r\nprofile-update-interval: 6\r\nzapret-vpn-service: 1\r\nConnection: close\r\n\r\n";
                    await s.WriteAsync(Encoding.ASCII.GetBytes(head)); await s.WriteAsync(body);
                }
            }
        });
    }
    public void Dispose() => _l.Stop();
}

[Collection("RealCores")]
public class ServicesTests
{
    static AppPaths TempPaths(string? core = null) { var d = Path.Combine(Path.GetTempPath(), "kvn-svc-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = core }; }

    [RealDataFact]
    public async Task Real_subscription_is_fetched_over_HTTP_saved_encrypted_reloaded_and_keeps_favorites_through_an_update()
    {
        var paths = TempPaths(); using var server = new RealBodyServer(RealData.Body("vless"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        var sub = await lib.AddSubscriptionAsync("", server.Url);
        var expected = RealData.LoadGolden().Count(g => g.source == "vless");
        Assert.Equal(expected, lib.State.Servers.Count); Assert.True(expected > 0);
        Assert.Equal("Test Sub", sub.Name); Assert.Equal(30, sub.UsedBytes); Assert.Equal(300, sub.TotalBytes); Assert.Equal(6, sub.UpdateHours); Assert.NotNull(sub.ExpiresAt);
        Assert.StartsWith("User-Agent: ZapretKVN/", server.LastUserAgent);
        // The file holds secrets: it must not contain any readable part of a link, the address or the subscription URL.
        var raw = Encoding.UTF8.GetString(File.ReadAllBytes(paths.StateFile));
        Assert.DoesNotContain("vless://", raw); Assert.DoesNotContain("127.0.0.1", raw); Assert.DoesNotContain(lib.State.Servers[0].Server, raw);
        // Reload from disk equals memory; a favorite survives an update (ids come from the content).
        lib.SetFavorite(lib.State.Servers[1].Id, true); lib.Select(lib.State.Servers[2].Id);
        var again = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        Assert.Equal(expected, again.State.Servers.Count); Assert.True(again.State.Servers[1].Favorite); Assert.Equal(lib.State.Servers[2].Id, again.Selected!.Id);
        await again.UpdateSubscriptionAsync(sub.Id);
        Assert.Equal(expected, again.State.Servers.Count); Assert.True(again.State.Servers.First(s => s.Id == lib.State.Servers[1].Id).Favorite); Assert.NotNull(again.Selected);
        again.RemoveSubscription(sub.Id); Assert.Empty(again.State.Servers); Assert.Null(again.Selected);
    }

    [RealDataFact]
    public async Task A_real_AWG_config_added_as_a_link_is_stored_and_planned_like_the_importer_result()
    {
        var lib = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService());
        var s = lib.AddLink(RealData.Text("awg.conf"));
        Assert.Equal(Kvn.Domain.ProtocolOwner.Of(new Kvn.Domain.NodeInfo(s.Scheme, s.Outbound["protocol"]?.ToString(), s.Outbound["type"]?.ToString())), Kvn.Domain.ProtocolCore.Amnezia);
        Assert.Equal(1, lib.State.Servers.Count); Assert.Equal("", s.SubscriptionId);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_bad_subscription_address_fails_before_anything_is_stored()
    {
        var lib = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService());
        await Assert.ThrowsAsync<SubscriptionFetchException>(() => lib.AddSubscriptionAsync("x", "ftp://example.com/sub"));
        await Assert.ThrowsAsync<SubscriptionFetchException>(() => lib.AddSubscriptionAsync("x", "http://127.0.0.1:1/none"));
        Assert.Empty(lib.State.Subscriptions);
    }

    [Fact]
    public void System_proxy_is_restored_to_exactly_the_previous_values()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        object? Get(string n) { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(n); }
        var before = (Get("ProxyEnable"), Get("ProxyServer"), Get("ProxyOverride"));
        var proxy = new SystemProxy(Path.Combine(TempPaths().DataDirectory, "backup.json"));
        proxy.Enable("127.0.0.1", 19999); Assert.Equal("127.0.0.1:19999", Get("ProxyServer")); Assert.Equal(1, Get("ProxyEnable"));
        proxy.Restore();
        Assert.Equal(before, (Get("ProxyEnable"), Get("ProxyServer"), Get("ProxyOverride")));
    }

    [RealCoreFact]
    public async Task Real_servers_connect_through_the_service_report_traffic_and_disconnect_clean()
    {
        foreach (var source in new[] { "vless", "hysteria2", "awg" })
        {
            var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            if (source == "awg") lib.AddLink(RealData.Text("awg.conf"));
            else { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync("t", srv.Url); }
            var server = lib.State.Servers.First(); var states = new List<LinkState>(); var coreLines = new List<string>(); double maxDown = 0; var traffic = new List<TrafficSample>();
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; svc.StateChanged += states.Add; svc.Log += e => { if (e.Kind == "log") lock (coreLines) coreLines.Add(e.Text); }; svc.Traffic += s => { lock (traffic) traffic.Add(s); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token);
            Assert.Equal(LinkState.On, svc.State);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
            for (int i = 0; i < 3; i++) Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
            await http.GetByteArrayAsync("http://speed.cloudflare.com/__down?bytes=2000000", cts.Token).ContinueWith(_ => { });
            await Task.Delay(1500, cts.Token);
            lock (traffic) { Assert.NotEmpty(traffic); maxDown = traffic.Max(t => t.DownBps); }
            Assert.True(maxDown > 0, $"{source}: the clash API reported no traffic");
            // The journal's reading of real core output: a level from the core's own tag, no colour codes and no core timestamp left in the text.
            string[] lines; lock (coreLines) lines = coreLines.ToArray(); Assert.NotEmpty(lines);
            foreach (var raw in lines) { var body = raw[(raw.IndexOf(']') + 1)..]; var (level, text) = CoreLogLine.Parse(body); Assert.Contains(level, new[] { "INFO", "WARN", "ERROR" }); if (text.Contains('\x1B')) Assert.Fail("escape sequence left: " + string.Join(" ", text[text.IndexOf('\x1B')..].Take(12).Select(c => ((int)c).ToString("X2")))); Assert.DoesNotMatch(@"^\d{4}[-/]\d{2}[-/]\d{2} \d", text); }
            if (source == "vless") Assert.Contains(lines, l => CoreLogLine.Parse(l[(l.IndexOf(']') + 1)..]) is ("WARN", var w) && w.Contains("common/errors"));   // Xray's own warnings stay warnings
            await svc.DisconnectAsync();
            Assert.Equal(LinkState.Off, svc.State); Assert.Equal(new[] { LinkState.Connecting, LinkState.On, LinkState.Stopping, LinkState.Off }, states);
            await Task.Delay(400);
            Assert.Equal(0, new[] { "xray", "sing-box", "hysteria", "zapret-amnezia" }.SelectMany(System.Diagnostics.Process.GetProcessesByName).Count(p => { try { return p.MainModule?.FileName?.StartsWith(RealCoreFactAttribute.CoreDir, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } }));
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"service {source}: peak {maxDown / 1e6:0.0} Mbit/s, {traffic.Count} traffic samples{Environment.NewLine}");
        }
    }
}

/// Not a check: a tool that prepares a data folder with the REAL test person's library (both subscriptions fetched live, plus the AWG config), so the real app
/// can be started and photographed on win10. Runs only when KVN_PREPARE_DATA names the folder. Prints counts only.
public class PrepareRealAppData
{
    [Fact]
    public async Task Prepare()
    {
        var dir = Environment.GetEnvironmentVariable("KVN_PREPARE_DATA"); if (string.IsNullOrEmpty(dir)) return;   // not requested: nothing to do (and nothing to assert)
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kvn-test-subscription");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)); var root = doc.RootElement;
        var paths = new AppPaths(AppContext.BaseDirectory, dir); Directory.CreateDirectory(dir);
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        foreach (var (name, key) in new[] { ("Test VLESS", "vless_subscription_url"), ("Test Hysteria2", "hysteria2_subscription_url") })
            await lib.AddSubscriptionAsync(name, root.GetProperty(key).GetString()!);
        lib.AddLink(root.GetProperty("awg_conf").GetString()!);
        File.WriteAllText(Path.Combine(dir, "prepared.txt"), $"subscriptions {lib.State.Subscriptions.Count}, servers {lib.State.Servers.Count}");
    }
}
