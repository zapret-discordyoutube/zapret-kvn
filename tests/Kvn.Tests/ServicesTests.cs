using System.Net;
using System.Net.Sockets;
using System.Text;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// A one-shot HTTP server that serves REAL recorded subscription bytes (the importer and the HTTP code path both run for real).
sealed class RealBodyServer : IDisposable
{
    readonly TcpListener _l = new(IPAddress.Loopback, 0); readonly Task _loop; public string Url => $"http://127.0.0.1:{((IPEndPoint)_l.LocalEndpoint).Port}/sub";
    public string? LastUserAgent { get; private set; }
    public string LastRequest { get; private set; } = "";
    public int Hits { get; private set; }
    /// The body served now (a test may change it between two requests, like a provider that renames a server).
    public byte[] Body { get; set; }
    /// When set, the server sends this validator and answers 304 to a request that carries it back.
    public string? Etag { get; set; }
    /// When set, every answer is this status with the reason text as its body (a provider that refuses).
    public int? Status { get; set; }
    /// Extra header lines of every answer (each ends with CRLF), like the service's own headers.
    public string ExtraHeaders { get; set; } = "";
    /// A provider that answers slowly: every answer waits this long first.
    public TimeSpan Delay { get; set; }
    /// When set, a request is announced here and answered only when the task it gives back ends.
    public Func<Task>? Asked { get; set; }
    /// The `profile-title` it sends (URL-encoded as on the wire); null sends none, like a provider that names nothing.
    public string? Title { get; set; } = "Test%20Sub";
    public RealBodyServer(byte[] body)
    {
        Body = body; _l.Start();
        _loop = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c; try { c = await _l.AcceptTcpClientAsync(); } catch { return; }
                using (c)
                {
                    var s = c.GetStream(); var buf = new byte[8192]; int n = await s.ReadAsync(buf); var req = Encoding.ASCII.GetString(buf, 0, n); Hits++; LastRequest = req; if (Asked is { } asked) await asked(); if (Delay > TimeSpan.Zero) await Task.Delay(Delay);
                    LastUserAgent = req.Split("\r\n").FirstOrDefault(l => l.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase));
                    string head; byte[] body = Body;
                    if (Status is { } code) { body = Encoding.ASCII.GetBytes("refused"); head = $"HTTP/1.1 {code} Refused\r\nContent-Length: {body.Length}\r\n{ExtraHeaders}Connection: close\r\n\r\n"; }
                    else if (Etag != null && req.Contains($"If-None-Match: {Etag}", StringComparison.OrdinalIgnoreCase)) { body = Array.Empty<byte>(); head = $"HTTP/1.1 304 Not Modified\r\nETag: {Etag}\r\n{ExtraHeaders}Connection: close\r\n\r\n"; }
                    else head = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n{(Etag != null ? $"ETag: {Etag}\r\n" : "")}{ExtraHeaders}subscription-userinfo: upload=10; download=20; total=300; expire=1893456000\r\n{(Title != null ? $"profile-title: {Title}\r\n" : "")}profile-update-interval: 6\r\nzapret-vpn-service: 1\r\nConnection: close\r\n\r\n";
                    await s.WriteAsync(Encoding.ASCII.GetBytes(head)); await s.WriteAsync(body);
                }
            }
        });
    }
    public void Dispose() => _l.Stop();
}

/// A bare HTTP proxy (absolute-URI GET) that serves one body: the "second route" of a subscription request, a VPN's HTTP port as the app sees it.
sealed class BareHttpProxy : IDisposable
{
    readonly TcpListener _l = new(IPAddress.Loopback, 0); public int Port => ((IPEndPoint)_l.LocalEndpoint).Port; public int Hits { get; private set; }
    public BareHttpProxy(byte[] body)
    {
        _l.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c; try { c = await _l.AcceptTcpClientAsync(); } catch { return; }
                using (c) { var s = c.GetStream(); var buf = new byte[8192]; await s.ReadAsync(buf); Hits++; await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n")); await s.WriteAsync(body); }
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
        lib.Flush();   // the state file is written off the caller's thread
        var raw = Encoding.UTF8.GetString(File.ReadAllBytes(paths.StateFile));
        Assert.DoesNotContain("vless://", raw); Assert.DoesNotContain("127.0.0.1", raw); Assert.DoesNotContain(lib.State.Servers[0].Server, raw);
        // Reload from disk equals memory; a favorite survives an update (ids come from the content).
        lib.SetFavorite(lib.State.Servers[1].Id, true); lib.Select(lib.State.Servers[2].Id);
        lib.Flush();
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
        Assert.Empty(lib.State.Subscriptions);
    }

    [Fact]
    public async Task A_subscription_that_cannot_be_reached_without_the_VPN_is_kept_and_loads_through_the_VPN_later()
    {
        var lib = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService());
        var sub = await lib.AddSubscriptionAsync("", "http://127.0.0.1:1/none");   // nothing listens: no answer on the direct route, and no VPN to try
        Assert.Single(lib.State.Subscriptions); Assert.Equal(Library.AwaitingName, sub.Name); Assert.True(sub.RetryViaTunnel); Assert.Equal(1, sub.FailureCount); Assert.True(sub.BackoffUntil > DateTime.UtcNow);
        Assert.False(Library.IsDue(sub, DateTime.UtcNow));   // the pause holds the schedule...
        Assert.Contains("VPN не был подключён", sub.LastError);   // ...and the user is told why
    }

    /// The service gives some lines a new key and changes nothing else (asked 2026-12-31): the row is the same one for the person, and a running connection has to be made anew only when it is their chosen line.
    [RealDataFact]
    public async Task A_new_key_in_the_same_line_keeps_the_choice_the_name_and_the_star()
    {
        var real = RealData.Body("vless"); using var server = new RealBodyServer(real) { Etag = "\"v1\"" }; var lib = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService()); var sub = await lib.AddSubscriptionAsync("", server.Url);
        var ids = lib.State.Servers.Select(s => s.Id).ToList(); var chosen = lib.State.Servers[2]; lib.Rename(chosen.Id, "My own name"); lib.SetFavorite(chosen.Id, true); lib.Select(chosen.Id);
        var lines = Kvn.Import.SubscriptionPayload.BodyText(real).Split('\n').Select(l => l.Trim()).ToArray(); string NewKey(string l) => System.Text.RegularExpressions.Regex.Replace(l, "^vless://[^@]+@", _ => $"vless://{Guid.NewGuid()}@");
        server.Body = Encoding.UTF8.GetBytes(string.Join("\n", lines.Select(l => l == chosen.Link ? l : NewKey(l)))); server.Etag = "\"v2\""; var others = await lib.UpdateSubscriptionAsync(sub.Id);
        Assert.Equal((0, 0, false), (others.Added, others.Removed, others.ReconnectRequired)); Assert.Equal(ids, lib.State.Servers.Select(s => s.Id));
        server.Body = Encoding.UTF8.GetBytes(string.Join("\n", lines.Select(NewKey))); server.Etag = "\"v3\""; var own = await lib.UpdateSubscriptionAsync(sub.Id);
        Assert.Equal((0, 0, true, ""), (own.Added, own.Removed, own.ReconnectRequired, own.LostRow)); Assert.Equal(ids, lib.State.Servers.Select(s => s.Id));
        var now = lib.Selected!; Assert.Equal((chosen.Id, "My own name", true), (now.Id, now.Name, now.Favorite)); Assert.NotEqual(chosen.Link, now.Link);
    }

    [RealDataFact]
    public async Task Refresh_keeps_what_the_user_did_asks_the_server_with_validators_and_pauses_after_a_refusal()
    {
        var paths = TempPaths(); var real = RealData.Body("vless"); using var server = new RealBodyServer(real) { Etag = "\"v1\"" };
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        var sub = await lib.AddSubscriptionAsync("", server.Url); var count = lib.State.Servers.Count; Assert.True(count > 2); Assert.Equal("\"v1\"", sub.Etag);
        // The user renames one server and marks another a favorite; the selected one is the third.
        var renamed = lib.State.Servers[0].Id; var favorite = lib.State.Servers[1].Id; var selected = lib.State.Servers[2].Id;
        lib.Rename(renamed, "My own name"); lib.SetFavorite(favorite, true); lib.Select(selected);
        // 1. A conditional request: the validator goes back, the server says 304, nothing changes.
        var hits = server.Hits; var same = await lib.UpdateSubscriptionAsync(sub.Id);
        Assert.True(same.NotModified); Assert.Contains("If-None-Match: \"v1\"", server.LastRequest); Assert.Equal(count, lib.State.Servers.Count); Assert.Equal(hits + 1, server.Hits);
        // 2. The provider renames every server (only the label after # changes): the user's rename stays, the others follow, favorite and selection survive, ids stay.
        var text = Kvn.Import.SubscriptionPayload.BodyText(real); var lines = text.Split('\n').Select(l => l.Trim()).ToArray();
        string Relabel(string l) { int h = l.IndexOf('#'); return h > 0 && l.Contains("://") ? l[..h] + "#Renamed%20" + Math.Abs(l.GetHashCode() % 10000) : l; }
        var changed = string.Join("\n", lines.Select(Relabel)); server.Body = Encoding.UTF8.GetBytes(changed); server.Etag = "\"v2\"";
        var ids = lib.State.Servers.Select(s => s.Id).ToList(); var outcome = await lib.UpdateSubscriptionAsync(sub.Id);
        Assert.False(outcome.NotModified); Assert.Equal(count, outcome.Updated); Assert.Equal(0, outcome.Added); Assert.Equal(0, outcome.Removed); Assert.False(outcome.ReconnectRequired);   // labels only: the running tunnel is not touched
        Assert.Equal(ids, lib.State.Servers.Select(s => s.Id).ToList());
        Assert.Equal("My own name", lib.State.Servers.First(s => s.Id == renamed).Name); Assert.True(lib.State.Servers.First(s => s.Id == favorite).Favorite);
        Assert.StartsWith("Renamed", lib.State.Servers.First(s => s.Id == favorite).Name); Assert.Equal(selected, lib.Selected!.Id);
        // 3. The provider drops the selected server: the selection moves, and the tunnel must restart.
        var dropped = lib.Selected!.Link; server.Body = Encoding.UTF8.GetBytes(string.Join("\n", lines.Select(Relabel).Where(l => l != dropped))); server.Etag = "\"v3\"";
        var gone = await lib.UpdateSubscriptionAsync(sub.Id); Assert.Equal(1, gone.Removed); Assert.True(gone.ReconnectRequired); Assert.NotEqual(selected, lib.Selected!.Id);
        // 4. A refusal is an answer, not a network failure: said in plain words, and the next try is paused (15 minutes, then an hour, then six).
        server.Status = 404; var e = await Assert.ThrowsAsync<SubscriptionFetchException>(() => lib.UpdateSubscriptionAsync(sub.Id, force: true));
        Assert.Contains("не знает эту ссылку", e.Message); Assert.Equal(1, sub.FailureCount); Assert.False(Library.IsDue(sub, DateTime.UtcNow)); Assert.True(Library.IsDue(sub, DateTime.UtcNow.AddMinutes(16)) || !sub.AutoUpdate || sub.LastSuccessAt!.Value.AddHours(sub.EffectiveIntervalHours) > DateTime.UtcNow.AddMinutes(16));
        Assert.Equal(count - 1, lib.State.Servers.Count);   // the failed refresh left the list as it was
        await Assert.ThrowsAsync<SubscriptionFetchException>(() => lib.UpdateSubscriptionAsync(sub.Id, force: true)); Assert.Equal(2, sub.FailureCount); Assert.True(sub.BackoffUntil > DateTime.UtcNow.AddMinutes(55));
        server.Status = null; await lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal(0, sub.FailureCount); Assert.Null(sub.BackoffUntil);
    }

    [RealDataFact]
    public async Task When_the_direct_route_gives_no_answer_the_VPN_route_carries_the_subscription()
    {
        using var proxy = new BareHttpProxy(RealData.Body("vless")); var lib = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService());
        // Nothing listens at the address itself: the direct route is refused at once, the route through the (stand-in) VPN proxy port delivers.
        var sub = await lib.AddSubscriptionAsync("Via VPN", "http://127.0.0.1:1/token", proxy.Port);
        Assert.True(lib.State.Servers.Count > 0); Assert.Equal(1, proxy.Hits); Assert.False(sub.RetryViaTunnel);
        // With no VPN a name that does not resolve is reported in plain words.
        var lib2 = new Library(new StateStore(TempPaths().StateFile), new SubscriptionService());
        var kept = await lib2.AddSubscriptionAsync("", "https://sub.invalid/token"); Assert.Contains("не удалось узнать адрес сервера (DNS)", kept.LastError);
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
    public async Task The_system_proxy_switch_decides_whether_Windows_proxy_is_touched_in_proxy_mode()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        object? Get(string n) { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(n); }
        var before = (Get("ProxyEnable"), Get("ProxyServer"), Get("ProxyOverride"));
        foreach (var switchOn in new[] { false, true })
        {
            var paths = TempPaths(RealCoreFactAttribute.CoreDir); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
            using var srv = new RealBodyServer(RealData.Body("vless")); await lib.AddSubscriptionAsync("t", srv.Url);
            await using var svc = new ConnectionService(paths) { SystemProxyEnabled = switchOn };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await svc.ConnectAsync(lib.State.Servers.First(), TunnelMode.Proxy, cts.Token);
            Assert.Equal(LinkState.On, svc.State);
            // The ports listen either way: a program set up by hand can use them.
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
            if (switchOn) { Assert.Equal(1, Get("ProxyEnable")); Assert.Equal($"127.0.0.1:{svc.HttpPort}", Get("ProxyServer")); }
            else Assert.Equal(before, (Get("ProxyEnable"), Get("ProxyServer"), Get("ProxyOverride")));
            await svc.DisconnectAsync();
            Assert.Equal(before, (Get("ProxyEnable"), Get("ProxyServer"), Get("ProxyOverride")));
        }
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
            for (int i = 0; i < 3; i++) { string page; try { page = await http.GetStringAsync("http://example.com/", cts.Token); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new Xunit.Sdk.XunitException($"{source}: no page through the recorded real server «{server.Name}» ({e.GetType().Name}: {e.Message}): the recorded server may be gone (the bodies in kvn-golden date from 2026-11-27)"); } Assert.Contains("Example Domain", page); }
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

[Collection("RealCores")]
public class SupervisorTests
{
    internal static async Task<Library> RealLibraryAsync(string stateFile)
    {
        var lib = new Library(new StateStore(stateFile), new SubscriptionService());
        foreach (var source in new[] { "vless", "hysteria2" }) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        lib.AddLink(RealData.Text("awg.conf")); return lib;
    }

    [RealDataFact]
    public async Task The_next_server_is_chosen_by_health_then_by_list_order_and_UDP_transports_are_told_apart()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-sup-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var lib = await RealLibraryAsync(Path.Combine(d, "state.dat")); var all = lib.State.Servers;
        Assert.False(ConnectionSupervisor.IsUdp(all.First(s => s.Scheme == "vless"))); Assert.True(ConnectionSupervisor.IsUdp(all.First(s => s.Scheme is "hysteria2" or "hy2"))); Assert.True(ConnectionSupervisor.IsUdp(all.First(s => s.Scheme is "awg" or "wireguard")));
        // Nothing measured: the next one in the list, wrapping around, never the current one.
        Assert.Equal(all[1].Id, ConnectionSupervisor.PickNext(all, all[0].Id, _ => null)!.Id); Assert.Equal(all[0].Id, ConnectionSupervisor.PickNext(all, all[^1].Id, _ => null)!.Id);
        Assert.Equal(all[0].Id, ConnectionSupervisor.PickNext(all, "no-such-id", _ => null)!.Id); Assert.Null(ConnectionSupervisor.PickNext(all.Take(1).ToList(), all[0].Id, _ => null));
        // Measured: a live server with the best speed wins, else the live one with the best ping.
        ServerHealth? Health(string id) => id == all[4].Id ? new(80, true, 30) : id == all[6].Id ? new(40, true, 90) : id == all[2].Id ? new(10, true, null) : id == all[3].Id ? new(5, false, 500) : null;
        Assert.Equal(all[6].Id, ConnectionSupervisor.PickNext(all, all[0].Id, Health)!.Id);
        Assert.Equal(all[2].Id, ConnectionSupervisor.PickNext(all, all[0].Id, id => id == all[2].Id ? new(10, true, null) : id == all[5].Id ? new(70, true, null) : null)!.Id);
    }

    /// What tells a server of the person's own that works from one that is silent, in the running program: the same real AmneziaWG server, and the same one asked on a port where nobody listens. The start already waits for the answer to the handshake, so the silent one is refused and says nothing.
    [RealCoreFact]
    public async Task Only_a_server_that_carried_data_proves_itself_in_the_running_service()
    {
        var conf = RealData.Text("awg.conf"); var silent = string.Join('\n', conf.Split('\n').Select(l => l.TrimStart().StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase) ? l[..l.LastIndexOf(':')] + ":9" : l));
        foreach (var (text, expected) in new[] { (silent, (string?)null), (conf, "awg") })
        {
            var d = Path.Combine(Path.GetTempPath(), "kvn-proof-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
            var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
            var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); var server = lib.AddLink(text); var proof = new Kvn.Services.Reports.ServerProof(); string? told = null; int readings = 0;
            await using var svc = new ConnectionService(paths) { ApplySystemProxy = false };
            svc.Attempt += a => { if (a.Succeeded) proof.Wait(Kvn.Services.Reports.ReportBridge.ProbeTargetFor(a.Server)!.Protocol, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); };
            svc.ConnectionsRead += (root, _, _) => { readings++; if (proof.Observe(root, _ => true) is { } protocol) told = protocol; };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)); 
            if (expected is null) { var refused = await Assert.ThrowsAsync<Kvn.Cores.SessionException>(() => svc.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token)); Assert.Contains("рукопожатие", refused.Message); Assert.NotEqual(LinkState.On, svc.State); Assert.Null(told); continue; }
            await svc.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(LinkState.On, svc.State);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(12) };
            var until = DateTime.UtcNow.AddSeconds(25); while (told is null && DateTime.UtcNow < until) { try { using var page = await http.GetAsync("https://www.gstatic.com/generate_204", cts.Token); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cts.IsCancellationRequested) { } await Task.Delay(500, cts.Token); }
            await svc.DisconnectAsync(); Assert.True(readings > 0, "the list of connections was never read"); Assert.Equal(expected, told);
        }
    }

    [RealCoreFact]
    public async Task A_core_that_dies_under_a_running_tunnel_is_started_again_by_the_supervisor()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-sup-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await RealLibraryAsync(paths.StateFile); var server = lib.State.Servers.First(s => s.Scheme == "vless");
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var states = new List<LinkState>(); svc.StateChanged += states.Add;
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { SameServerDelay = TimeSpan.FromMilliseconds(500), NetworkPoll = TimeSpan.FromMinutes(5) };
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(l); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await sup.ConnectAsync(server, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(LinkState.On, svc.State);
        // The server's core dies by itself (the real Xray process of this session is killed from outside).
        var xray = System.Diagnostics.Process.GetProcessesByName("xray").Where(p => { try { return p.MainModule?.FileName?.StartsWith(RealCoreFactAttribute.CoreDir, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } }).ToList(); Assert.NotEmpty(xray);
        foreach (var p in xray) p.Kill();
        // ConnectionService notices, tears everything down and reports; the supervisor starts the same server again.
        var deadline = DateTime.UtcNow.AddSeconds(60); while (DateTime.UtcNow < deadline && !(states.Count(x => x == LinkState.On) >= 2 && svc.State == LinkState.On)) await Task.Delay(300, cts.Token);
        Assert.True(states.Count(x => x == LinkState.On) >= 2 && svc.State == LinkState.On, "the tunnel did not come back: " + string.Join(" | ", states) + " / " + string.Join(" | ", log));
        using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
        Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
        Assert.Contains(log, l => l.Contains("запускаю заново"));
        // A deliberate disconnect is NOT undone.
        await sup.DisconnectAsync(); await Task.Delay(4000, cts.Token); Assert.Equal(LinkState.Off, svc.State); Assert.False(sup.Desired);
    }

    /// A real peer that accepts the TCP connection and never answers (a line like the owner's silent entry): nothing is simulated except that the line's address is this listener.
    sealed class SilentListener : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _l = new(System.Net.IPAddress.Loopback, 0); readonly List<System.Net.Sockets.TcpClient> _held = new(); readonly CancellationTokenSource _cts = new();
        public int Port => ((System.Net.IPEndPoint)_l.LocalEndpoint).Port;
        public SilentListener() { _l.Start(); _ = Task.Run(async () => { try { while (!_cts.IsCancellationRequested) { var c = await _l.AcceptTcpClientAsync(_cts.Token); lock (_held) _held.Add(c); } } catch (Exception) { } }); }
        public void Dispose() { _cts.Cancel(); _l.Stop(); lock (_held) foreach (var c in _held) c.Dispose(); }
    }

    [RealCoreFact]
    public async Task A_silent_fresh_line_is_left_within_seconds_for_another_line_even_when_the_person_chose_it()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-ff-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await RealLibraryAsync(paths.StateFile); var real = lib.State.Servers.First(s => s.Scheme == "vless");
        using var silent = new SilentListener(); var silentLink = System.Text.RegularExpressions.Regex.Replace(real.Link, @"@[^:/?#]+:\d+", $"@127.0.0.1:{silent.Port}"); Assert.NotEqual(real.Link, silentLink);
        var silentServer = lib.AddLink(silentLink);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { SameServerDelay = TimeSpan.FromMilliseconds(500), NetworkPoll = TimeSpan.FromMinutes(5) };
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(l); };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        await sup.ConnectAsync(silentServer, TunnelMode.Proxy, ct: cts.Token);   // the person's own click: manual
        Assert.Equal(LinkState.On, svc.State); Assert.Equal(silentServer.Id, svc.Current!.Id);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && !(svc.State == LinkState.On && svc.Current?.Id != silentServer.Id)) await Task.Delay(300, cts.Token);
        string[] lines; lock (log) lines = log.ToArray();
        Assert.True(svc.State == LinkState.On && svc.Current?.Id != silentServer.Id, "the silent line was not left: " + string.Join(" | ", lines));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"the silent line was left only after {clock.Elapsed.TotalSeconds:0} s");   // 5 s fresh + the 5 s answer deadline + the switch, not 35 s
        Assert.Contains(lines, l => l.Contains("линия молчит")); Assert.True(sup.Book.InBackoff(silentServer.Id, DateTime.UtcNow));
        using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
        Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"silent fresh line left after {clock.Elapsed.TotalSeconds:0.0} s\n"); await sup.DisconnectAsync();
    }

    /// The person's own line that fails and later works again: a listener that first holds every connection without a byte (the line is silent) and, once `Forward` is set, pipes new
    /// connections to the REAL server of the same real link (the line answers again). Only the line's address is this listener; the keys, the cores and the server are real.
    sealed class RecoveringListener : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _l = new(System.Net.IPAddress.Loopback, 0); readonly List<IDisposable> _held = new(); readonly CancellationTokenSource _cts = new(); readonly string _host; readonly int _port;
        public volatile bool Forward; public int Forwarded, Taken;
        /// Every new connection waits this long for the server (a slow path); only one of `OneOf` is led to the server, the others stay silent (a sick exit). What is open lives on.
        public volatile int DelayMs, OneOf = 1;
        /// Nothing comes from the server while this is on; what we send still leaves, and what waited comes afterwards (a short break of the road).
        public volatile bool Hush;
        public int Port => ((System.Net.IPEndPoint)_l.LocalEndpoint).Port;
        public RecoveringListener(string host, int port)
        {
            _host = host; _port = port; _l.Start();
            _ = Task.Run(async () => { try { while (!_cts.IsCancellationRequested) { var c = await _l.AcceptTcpClientAsync(_cts.Token); lock (_held) _held.Add(c); if (Forward && Interlocked.Increment(ref Taken) % OneOf == 0) _ = PipeAsync(c); } } catch (Exception) { } });
        }
        async Task BackAsync(System.Net.Sockets.NetworkStream from, System.Net.Sockets.NetworkStream to)
        {
            var buffer = new byte[65536]; int n; while ((n = await from.ReadAsync(buffer, _cts.Token)) > 0) { while (Hush) await Task.Delay(10, _cts.Token); await to.WriteAsync(buffer.AsMemory(0, n), _cts.Token); }
        }
        async Task PipeAsync(System.Net.Sockets.TcpClient inbound)
        {
            try
            {
                if (DelayMs > 0) await Task.Delay(DelayMs, _cts.Token); var outbound = new System.Net.Sockets.TcpClient(); lock (_held) _held.Add(outbound); await outbound.ConnectAsync(_host, _port, _cts.Token); Interlocked.Increment(ref Forwarded);
                var a = inbound.GetStream(); var b = outbound.GetStream();
                await Task.WhenAny(a.CopyToAsync(b, _cts.Token), BackAsync(b, a));
            }
            catch (Exception) { }
            finally { inbound.Dispose(); }
        }
        public void Dispose() { _cts.Cancel(); _l.Stop(); lock (_held) foreach (var c in _held) c.Dispose(); }
    }

    sealed class RaceRig : IAsyncDisposable
    {
        public required Library Lib; public required ConnectionService Svc; public required ConnectionSupervisor Sup; readonly List<string> _log = new(); public string Lines { get { lock (_log) return string.Join(Environment.NewLine, _log); } }
        public static async Task<(Library Lib, AppPaths Paths, StoredServer Real)> BeginAsync()
        {
            var d = Path.Combine(Path.GetTempPath(), "kvn-race-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
            var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
            var all = await RealLibraryAsync(paths.StateFile + ".all"); return (new Library(new StateStore(paths.StateFile), new SubscriptionService()), paths, all.State.Servers.Where(s => s.Scheme == "vless").OrderBy(s => s.Outbound["streamSettings"]?["network"]?.ToString() switch { null or "tcp" or "raw" => 0, "ws" => 1, "grpc" => 9 /* Xray gives a gRPC connection five seconds, whatever we wait */, _ => 2 }).First());
        }
        public static RaceRig Of(Library lib, AppPaths paths, SupervisorSettings settings)
        {
            var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var probe = new LatencyProbe(new CoreBundle(paths.CoreDirectory), Path.Combine(paths.DataDirectory, "speedtest"), svc.Dns);
            var sup = new ConnectionSupervisor(svc, lib, () => settings) { NetworkPoll = TimeSpan.FromMinutes(5), ReturnProbe = ConnectionSupervisor.DirectReturnProbe(probe, new ProbeGate(), () => false, () => svc.TunInterface) };
            var rig = new RaceRig { Lib = lib, Svc = svc, Sup = sup }; void Add(string l) { lock (rig._log) rig._log.Add($"{DateTime.UtcNow:HH:mm:ss} {l}"); } sup.Log += Add; svc.Log += e => Add(e.Text); return rig;
        }
        public static string At(StoredServer real, int port) => At(real.Link, port);
        public static string At(string link, int port) => System.Text.RegularExpressions.Regex.Replace(link, @"@[^:/?#]+:\d+", $"@127.0.0.1:{port}");
        public async ValueTask DisposeAsync() { await Sup.DisconnectAsync(); Sup.Dispose(); await Svc.DisposeAsync(); }
    }

    /// Until 1.0.34 a line whose first answer took more than five seconds was left for the next one of the list, whether that one worked or not (Android 0.7.40 lost 29 % of its failed starts that way).
    [RealCoreFact]
    public async Task A_slow_line_is_kept_while_no_other_line_answers()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var path = new RecoveringListener(real.Server, real.Port) { Forward = true, DelayMs = 5500 /* Xray itself gives the start of a WebSocket line 8 s */ }; using var dead = new SilentListener();
        var slow = lib.AddLink(RaceRig.At(real, path.Port)); lib.AddLink(RaceRig.At(real, dead.Port)); await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await rig.Sup.ConnectAsync(slow, TunnelMode.Proxy, ct: cts.Token);
        for (var until = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < until && !rig.Lines.Contains("ответил позже обычного");) await Task.Delay(300, cts.Token);
        Assert.True(rig.Lines.Contains("ответил позже обычного") && rig.Svc.Current?.Id == slow.Id, rig.Lines); Assert.False(rig.Sup.Book.InBackoff(slow.Id, DateTime.UtcNow));
    }

    /// Nobody answered at first (a short trouble of the network), so the line was kept; it is really dead, and the spare one is found when it comes back.
    [RealCoreFact]
    public async Task A_dead_line_kept_because_nobody_answered_is_left_when_a_spare_one_comes_back()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var dead = new SilentListener(); using var back = new RecoveringListener(real.Server, real.Port); var pick = lib.AddLink(RaceRig.At(real, dead.Port)); var spare = lib.AddLink(RaceRig.At(real, back.Port));
        await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200)); await rig.Sup.ConnectAsync(pick, TunnelMode.Proxy, ct: cts.Token);
        for (var until = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < until && !rig.Lines.Contains("другие серверы тоже не отвечают");) await Task.Delay(300, cts.Token);
        Assert.True(rig.Lines.Contains("другие серверы тоже не отвечают") && rig.Svc.Current?.Id == pick.Id, rig.Lines); back.Forward = true;
        for (var until = DateTime.UtcNow.AddSeconds(100); DateTime.UtcNow < until && !(rig.Svc.State == LinkState.On && rig.Svc.Current?.Id == spare.Id);) await Task.Delay(300, cts.Token);
        Assert.True(rig.Svc.State == LinkState.On && rig.Svc.Current?.Id == spare.Id, rig.Lines);
    }

    /// The start of a NaiveProxy line itself: its server takes the connection and says nothing, a spare line answers, and the start goes on with exactly that one. The report says the server failed, not that the person cancelled.
    [RealNaiveFact]
    public async Task A_silent_start_goes_over_to_the_line_that_answered()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var dead = new SilentListener(); var key = File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim(); var silent = lib.AddLink(RaceRig.At(key, dead.Port)); var spare = lib.AddLink(real.Link);
        await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); var ended = new List<Kvn.Services.Reports.ConnectAttempt>(); rig.Svc.Attempt += a => { lock (ended) ended.Add(a); }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var clock = System.Diagnostics.Stopwatch.StartNew(); await rig.Sup.ConnectAsync(silent, TunnelMode.Proxy, ct: cts.Token); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"silent naive start -> the spare that answered in {clock.Elapsed.TotalSeconds:0.0} s\n");
        Assert.Equal(spare.Id, rig.Svc.Current?.Id); Assert.Contains("[start-race]", rig.Lines); Kvn.Services.Reports.ConnectAttempt first; lock (ended) first = ended[0]; Assert.True(first is { Succeeded: false, Cancelled: false, ErrorKind: "ProbeFailed", EntryAnswerMs: null, FirstDataMs: null }, rig.Lines);
    }

    /// An exit that answers one new connection of four while the rest of the line lives on: new connections go to a line of ANOTHER server; the second line of the same server, which would fail the same way, is not asked.
    [RealCoreFact]
    public async Task A_sick_exit_is_left_for_another_server()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var path = new RecoveringListener(real.Server, real.Port) { Forward = true }; var pick = lib.AddLink(RaceRig.At(real, path.Port)); using var twin = new SilentListener(); var same = lib.AddLink(RaceRig.At(real, twin.Port)); var other = lib.AddLink(real.Link);
        await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings(FreshWindowSeconds: 15, DeadLinkSeconds: 120, CooldownSeconds: 1, ReplaceHandPicked: true)); rig.Sup.ExitOf = s => s.Id == other.Id ? "b" : "a"; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        await rig.Sup.ConnectAsync(pick, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(0, await rig.Svc.SilentSitesAsync(TimeSpan.FromSeconds(10), cts.Token)); await Task.Delay(TimeSpan.FromSeconds(16), cts.Token); path.OneOf = 4;
        var sites = new[] { "www.google.com", "www.youtube.com", "www.wikipedia.org", "github.com", "www.mozilla.org", "www.python.org", "www.debian.org", "www.kernel.org" };
        for (var until = DateTime.UtcNow.AddSeconds(80); DateTime.UtcNow < until && rig.Svc.Current?.Id == pick.Id; await Task.Delay(4000, cts.Token))
            foreach (var site in sites) _ = Task.Run(async () => { try { using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{rig.Svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(9) }; using var _ = await http.GetAsync($"https://{site}/"); } catch (Exception) { } });
        Assert.True(rig.Svc.Current?.Id == other.Id, rig.Lines); Assert.Contains(ConnectionSupervisor.SickExitReason, rig.Lines); Assert.True(rig.Sup.Book.InBackoff(same.Id, DateTime.UtcNow.AddMinutes(50)));
    }

    /// Owner 2026-12-11: after the app left the person's own server because it failed, it goes back once that server answers. The whole path on real cores: the click on the pick, the silent pick
    /// left within seconds, the checks of the pick from outside the tunnel (a temporary copy of its own core) while it stays silent, the pick answering again and the app returning to it by itself.
    /// The schedule (3, 5, 10 … minutes) runs in seconds here (`Scale`); the 1-minute failure back-off of the pick is the real one.
    [RealCoreFact]
    public async Task The_persons_own_line_left_for_a_failure_is_returned_to_once_it_answers_again()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-fb-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await RealLibraryAsync(paths.StateFile); var real = lib.State.Servers.First(s => s.Scheme == "vless");
        using var line = new RecoveringListener(real.Server, real.Port); var pickLink = System.Text.RegularExpressions.Regex.Replace(real.Link, @"@[^:/?#]+:\d+", $"@127.0.0.1:{line.Port}"); Assert.NotEqual(real.Link, pickLink);
        var pick = lib.AddLink(pickLink);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, PoolProvider = () => lib.State.Servers.ToList() };   // the pool of the app: the pick is reached without a restart
        var probe = new LatencyProbe(new CoreBundle(paths.CoreDirectory), Path.Combine(d, "speedtest"), svc.Dns); var gate = new ProbeGate();
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { SameServerDelay = TimeSpan.FromMilliseconds(500), NetworkPoll = TimeSpan.FromMinutes(5), FailbackPoll = TimeSpan.FromSeconds(1), ReturnProbe = ConnectionSupervisor.DirectReturnProbe(probe, gate, () => false) };
        sup.Failback.Scale = 1.0 / 60;   // the minutes of the schedule become seconds
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(DateTime.UtcNow.ToString("HH:mm:ss") + " " + l); };
        var switched = new List<string>(); sup.Switched += (s, why) => { lock (switched) switched.Add(s.Id + " | " + why); };
        string Lines() { lock (log) return string.Join(" | ", log); }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(300));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await sup.ConnectAsync(pick, TunnelMode.Proxy, ct: cts.Token);   // the person's own click on their server
        Assert.Equal(pick.Id, lib.State.PickedServerId);
        // 1. the pick is silent: left for another line, and the way back is armed and kept on disk
        while (clock.Elapsed < TimeSpan.FromSeconds(60) && !(svc.State == LinkState.On && svc.Current?.Id != pick.Id)) await Task.Delay(300, cts.Token);
        Assert.True(svc.State == LinkState.On && svc.Current?.Id != pick.Id, "the silent pick was not left: " + Lines());
        var left = clock.Elapsed; var away = svc.Current!.Id;
        Assert.True(sup.Failback.Pending, Lines()); Assert.Equal(pick.Id, sup.Failback.PickId); Assert.Equal(away, sup.Failback.AwayOn);
        Assert.Equal(pick.Id, lib.State.PickedServerId); Assert.NotNull(lib.State.PickLeftAt); Assert.Equal(away, lib.State.PickAwayOn); Assert.Equal(away, lib.State.SelectedServerId);
        // 2. while it stays silent the app checks it and stays where it is (the first check waits for the pick's real 1-minute failure back-off)
        while (clock.Elapsed < TimeSpan.FromSeconds(150) && !Lines().Contains("пока не отвечает")) await Task.Delay(500, cts.Token);
        Assert.Contains("пока не отвечает", Lines()); Assert.Equal(away, svc.Current?.Id); Assert.True(sup.Failback.Pending);
        var noAnswerAt = clock.Elapsed;
        // 3. the pick answers again: the app goes back to it by itself, says why, and the wait is over; what is open on the other line (a call) is not cut
        await using var call = await OpenCall.BeginAsync(svc.HttpPort, cts.Token); await Task.Delay(3000, cts.Token); Assert.True(call.Answers > 0, call.Ended);
        line.Forward = true; var answering = clock.Elapsed;
        while (clock.Elapsed < answering + TimeSpan.FromSeconds(60) && !(svc.State == LinkState.On && svc.Current?.Id == pick.Id)) await Task.Delay(300, cts.Token);
        Assert.True(svc.State == LinkState.On && svc.Current?.Id == pick.Id, "the app did not return to the pick: " + Lines());
        var back = clock.Elapsed;
        lock (switched) Assert.Contains(switched, x => x == pick.Id + " | " + ConnectionSupervisor.ReturnReason);
        Assert.False(sup.Failback.Pending); Assert.Null(lib.State.PickLeftAt); Assert.Equal(pick.Id, lib.State.SelectedServerId); Assert.Equal(pick.Id, lib.State.PickedServerId);
        Assert.Contains(gate.Journal(), r => r.Kind == ProbeGate.Kind.Return);
        Assert.True(line.Forwarded > 0); int before = call.Answers; await Task.Delay(6000, cts.Token); Assert.True(call.Ended.Length == 0 && call.Answers >= before + 3, $"the return cut an open connection ({call.Ended}, {before} -> {call.Answers}): " + Lines());
        // the returned line carries traffic (it stays after its fresh window too)
        using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
        Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
        await Task.Delay(TimeSpan.FromSeconds(12), cts.Token); Assert.Equal(pick.Id, svc.Current?.Id);
        int checks = gate.Journal().Count(r => r.Kind == ProbeGate.Kind.Return);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"failback: pick left after {left.TotalSeconds:0.0} s, first no-answer check at {noAnswerAt.TotalSeconds:0.0} s, line answering from {answering.TotalSeconds:0.0} s, back on the pick at {back.TotalSeconds:0.0} s ({(back - answering).TotalSeconds:0.0} s later), {checks} return checks\n");
        await sup.DisconnectAsync();
    }

    /// The pick is outside the running pool (as every NaiveProxy, Hysteria2 and AmneziaWG line is): the way back needs a restart. While something goes on (a call) the app stays where it is and does not even ask, and goes back after a quiet minute.
    [RealCoreFact]
    public async Task A_return_that_needs_a_restart_waits_until_nothing_is_going_on()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var line = new RecoveringListener(real.Server, real.Port); var pick = lib.AddLink(RaceRig.At(real, line.Port)); var spare = lib.AddLink(real.Link);
        await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); rig.Sup.FailbackPoll = TimeSpan.FromSeconds(1); rig.Sup.Failback.Scale = 1.0 / 60; rig.Sup.QuietRetry = TimeSpan.FromSeconds(3); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(400));
        await rig.Sup.ConnectAsync(pick, TunnelMode.Proxy, ct: cts.Token); for (var until = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < until && !(rig.Svc.State == LinkState.On && rig.Svc.Current?.Id == spare.Id); await Task.Delay(300, cts.Token)) { }
        Assert.True(rig.Svc.Current?.Id == spare.Id && rig.Sup.Failback.Pending, rig.Lines); Assert.Empty(rig.Svc.HotIds.Where(id => id == pick.Id));
        line.Forward = true; await using (var call = await OpenCall.BeginAsync(rig.Svc.HttpPort, cts.Token, heavy: true))
        {
            await Task.Delay(TimeSpan.FromSeconds(100), cts.Token);   // past the pick's 1-minute back-off and the first check
            Assert.True(rig.Svc.Current?.Id == spare.Id && call.Ended.Length == 0, call.Ended + " | " + rig.Lines); Assert.Contains("жду минуту тишины", rig.Lines); Assert.True(rig.Sup.Failback.Pending);
        }
        for (var until = DateTime.UtcNow.AddSeconds(120); DateTime.UtcNow < until && rig.Svc.Current?.Id != pick.Id; await Task.Delay(1000, cts.Token)) { }
        Assert.True(rig.Svc.Current?.Id == pick.Id && !rig.Sup.Failback.Pending, rig.Lines);
    }

    /// The speed check moves to a faster server under a talk: the talk lives on where it began, the download is cut and asked again. Two ways to one real server stand for the slow and the fast one.
    [RealCoreFact]
    public async Task A_move_to_a_faster_server_keeps_the_talk_and_ends_the_downloads()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var slowRoad = new RecoveringListener(real.Server, real.Port) { Forward = true }; using var fastRoad = new RecoveringListener(real.Server, real.Port) { Forward = true };
        var slow = lib.AddLink(RaceRig.At(real, slowRoad.Port)); var fast = lib.AddLink(RaceRig.At(real, fastRoad.Port)); await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); rig.Svc.PoolProvider = () => lib.State.Servers.ToList(); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await rig.Sup.ConnectAsync(slow, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(slow.Id, rig.Svc.Current?.Id); await using var talk = await UdpTalk.BeginAsync(rig.Svc.SocksPort, cts.Token); await using var download = await OpenCall.BeginAsync(rig.Svc.HttpPort, cts.Token);
        await Task.Delay(8000, cts.Token); Assert.True(talk.Answers > 40 && download.Answers > 3, $"{talk.Answers} {download.Answers} {download.Ended}"); var open = await rig.Svc.OpenFlowsAsync(cts.Token); Assert.True(open.Close.Count > 0, "the download is not seen");
        await rig.Sup.SwitchSmartAsync(fast, "умная проверка скорости"); Assert.True(rig.Svc.Current?.Id == fast.Id, rig.Lines); int before = talk.Answers; await Task.Delay(6000, cts.Token);
        Assert.True(talk.Answers >= before + 40, $"the talk was cut ({before} -> {talk.Answers}): {rig.Lines}"); Assert.True(download.Ended.Length > 0, "the slow download goes on where it was"); Assert.True(fastRoad.Forwarded > 0 || (await Fresh(rig.Svc.HttpPort)), "nothing goes through the faster server");
    }
    /// The service says that the entry of a line restarts in four minutes: the person chose the line by hand, and still new connections go to the other one before it, while the talk goes on through the old one. The way back is closed until half an hour after the restart.
    [RealCoreFact]
    public async Task A_line_that_restarts_soon_is_left_without_cutting_the_talk_and_the_choice_is_kept()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var oldRoad = new RecoveringListener(real.Server, real.Port) { Forward = true }; using var spareRoad = new RecoveringListener(real.Server, real.Port) { Forward = true };
        var mine = lib.AddLink(RaceRig.At(real, oldRoad.Port)); var spare = lib.AddLink(RaceRig.At(real, spareRoad.Port)); await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); rig.Svc.PoolProvider = () => lib.State.Servers.ToList(); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200));
        DateTime? at = null; rig.Sup.RestartOf = s => s.Id == mine.Id ? at : null; await rig.Sup.ConnectAsync(mine, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(mine.Id, rig.Svc.Current?.Id); await using var talk = await UdpTalk.BeginAsync(rig.Svc.SocksPort, cts.Token); await Task.Delay(5000, cts.Token); Assert.True(talk.Answers > 40, $"{talk.Answers}");
        at = DateTime.UtcNow.AddMinutes(4); while (rig.Svc.Current?.Id != spare.Id && !cts.IsCancellationRequested) await Task.Delay(500); Assert.True(rig.Svc.Current?.Id == spare.Id, rig.Lines);
        int before = talk.Answers; await Task.Delay(6000, cts.Token); Assert.True(talk.Answers >= before + 80, $"the talk was cut ({before} -> {talk.Answers}): {rig.Lines}"); Assert.True(await Fresh(rig.Svc.HttpPort));
        Assert.Equal((mine.Id, true), (rig.Sup.Failback.PickId, rig.Sup.Failback.Pending)); Assert.InRange(rig.Sup.Failback.NextAt, at.Value.AddMinutes(29), at.Value.AddMinutes(31)); Assert.Contains(ConnectionSupervisor.RestartReason, rig.Lines);
    }
    /// «Перейти» of the hint about a line that loses connections: the other line becomes the choice of the person, the talk goes on, nothing leads back.
    [RealCoreFact]
    public async Task The_person_leaves_a_line_that_loses_connections_without_losing_the_talk()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var badRoad = new RecoveringListener(real.Server, real.Port) { Forward = true }; using var goodRoad = new RecoveringListener(real.Server, real.Port) { Forward = true }; using var alsoBad = new RecoveringListener(real.Server, real.Port) { Forward = true };
        var bad = lib.AddLink(RaceRig.At(real, badRoad.Port)); var worse = lib.AddLink(RaceRig.At(real, alsoBad.Port)); var good = lib.AddLink(RaceRig.At(real, goodRoad.Port)); await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); rig.Svc.PoolProvider = () => lib.State.Servers.ToList(); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        rig.Sup.DropsConnections = s => s.Id != good.Id; await rig.Sup.ConnectAsync(bad, TunnelMode.Proxy, ct: cts.Token); await using var talk = await UdpTalk.BeginAsync(rig.Svc.SocksPort, cts.Token); await Task.Delay(4000, cts.Token);
        Assert.True(await rig.Sup.LeaveDroppingAsync(), rig.Lines); Assert.Equal(good.Id, rig.Svc.Current?.Id); int before = talk.Answers; await Task.Delay(5000, cts.Token); Assert.True(talk.Answers >= before + 60, $"{before} -> {talk.Answers}"); Assert.Equal((good.Id, false), (rig.Sup.Failback.PickId, rig.Sup.Failback.Pending));
    }
    /// Owner 2026-12-31: a live connection is never cut by us. The line in use dies: another line of the running pool takes its place, no core is started again, so a connection past the VPN goes on. The second line is dead too and never answers: then the core starts anew
    /// on the third one, which also cures a core that hangs.
    [RealCoreFact] public Task A_dead_line_is_replaced_in_the_running_pool() => DeadLine(secondIsDeadToo: false);
    [RealCoreFact] public Task A_replacement_that_never_answers_is_left_by_a_new_start() => DeadLine(secondIsDeadToo: true);
    static async Task DeadLine(bool secondIsDeadToo)
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var first = new RecoveringListener(real.Server, real.Port) { Forward = true }; using var second = new RecoveringListener(real.Server, real.Port) { Forward = true }; using var third = new RecoveringListener(real.Server, real.Port) { Forward = true };
        var a = lib.AddLink(RaceRig.At(real, first.Port)); var b = lib.AddLink(RaceRig.At(real, second.Port)); var c = lib.AddLink(RaceRig.At(real, third.Port)); await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings(FreshWindowSeconds: 15, DeadLinkSeconds: 8, CooldownSeconds: 1, ReplaceHandPicked: true)); rig.Svc.PoolProvider = () => lib.State.Servers.ToList();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200)); await rig.Sup.ConnectAsync(a, TunnelMode.Proxy, ct: cts.Token); Assert.True(await Fresh(rig.Svc.HttpPort), rig.Lines); await Task.Delay(TimeSpan.FromSeconds(17), cts.Token);
        HashSet<int> Cores() => System.Diagnostics.Process.GetProcesses().Where(p => p.ProcessName.StartsWith("xray") || p.ProcessName.StartsWith("sing-box")).Select(p => p.Id).ToHashSet(); var before = Cores();
        async Task<StoredServer> LeftAsync(StoredServer from) { while (rig.Svc.State != LinkState.On || rig.Svc.Current?.Id == from.Id) await Task.Delay(200, cts.Token); return rig.Svc.Current!; }
        var clock = System.Diagnostics.Stopwatch.StartNew(); second.Hush = secondIsDeadToo; first.Hush = true; var next = await LeftAsync(a); var left = clock.Elapsed; Assert.True(Cores().SetEquals(before), "a core was started again\n" + rig.Lines); Assert.Contains("переключено без перезапуска", rig.Lines);
        if (secondIsDeadToo) { Assert.Equal(b.Id, next.Id); next = await LeftAsync(b); Assert.Equal(c.Id, next.Id); Assert.False(Cores().SetEquals(before), "no new start after a replacement that never answered\n" + rig.Lines); }
        Assert.True(await Fresh(rig.Svc.HttpPort), rig.Lines); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"dead line replaced in the pool (the second dead too: {secondIsDeadToo}): left after {left.TotalSeconds:0.0} s, a page after {clock.Elapsed.TotalSeconds:0.0} s\n" + string.Join("\n", rig.Lines.Split('\n').Where(l => l.Contains("[supervisor]") || l.Contains("[auto-switch]")).TakeLast(14)) + "\n");
    }
    static async Task<bool> Fresh(int port) { using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{port}") }) { Timeout = TimeSpan.FromSeconds(20) }; return (await http.GetAsync("http://www.gstatic.com/generate_204")).StatusCode == HttpStatusCode.NoContent; }

    /// A call where both sides are quiet for a while keeps its socket: the address the other side sees (the answer of a public STUN server) is the same after 15 and 40 seconds of silence. Until 1.0.41 the core closed it after 10 s.
    [RealCoreFact]
    public async Task A_quiet_call_keeps_the_address_the_other_side_sends_to()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180)); await svc.ConnectAsync(lib.AddLink(real.Link), TunnelMode.Proxy, cts.Token);
        using var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", svc.SocksPort, cts.Token); var s = c.GetStream(); var b = new byte[64]; await s.WriteAsync(new byte[] { 5, 1, 0 }, cts.Token); await s.ReadExactlyAsync(b.AsMemory(0, 2), cts.Token); await s.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, cts.Token); await s.ReadExactlyAsync(b.AsMemory(0, 10), cts.Token);
        var relay = new IPEndPoint(IPAddress.Loopback, (b[8] << 8) | b[9]); using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); var ask = new byte[30]; ask[3] = 1; new byte[] { 162, 159, 207, 0, 3478 >> 8, 3478 & 255, 0, 1, 0, 0, 0x21, 0x12, 0xA4, 0x42 }.CopyTo(ask, 4);
        async Task<string> Seen()
        {
            for (int i = 0; i < 5; i++)
            {
                Random.Shared.NextBytes(ask.AsSpan(18)); await udp.SendAsync(ask, relay, cts.Token); byte[] a; try { a = (await udp.ReceiveAsync(cts.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(3), cts.Token)).Buffer; } catch (TimeoutException) { continue; }
                for (int at = 30; at + 4 <= a.Length; at += 4 + ((a[at + 2] << 8 | a[at + 3]) + 3 & ~3)) if (a[at] == 0 && a[at + 1] == 0x20) return Convert.ToHexString(a, at + 4, a[at + 2] << 8 | a[at + 3]);
            }
            return "no answer";
        }
        var first = await Seen(); Assert.NotEqual("no answer", first); foreach (var quiet in new[] { 15, 40 }) { await Task.Delay(TimeSpan.FromSeconds(quiet), cts.Token); Assert.Equal(first, await Seen()); }
    }

    /// A connection where nobody said a word for eleven minutes is still open and still answers (`XrayPatience`): Xray itself closed it after five to ten. The far side is a public MQTT broker, whose rule lets a client that asked for no keep-alive be silent for ever and
    /// answers it at once. The server has a limit of its own, so this proves both ends.
    [RealCoreFact]
    public async Task A_connection_that_was_silent_for_eleven_minutes_still_answers()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(780)); await svc.ConnectAsync(lib.AddLink(real.Link), TunnelMode.Proxy, cts.Token);
        using var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", svc.HttpPort, cts.Token); var s = c.GetStream(); await s.WriteAsync(Encoding.ASCII.GetBytes("CONNECT test.mosquitto.org:1883 HTTP/1.1\r\nHost: test.mosquitto.org:1883\r\n\r\n"), cts.Token);
        var b = new byte[4096]; int n = await s.ReadAsync(b, cts.Token); Assert.Contains(" 200", Encoding.ASCII.GetString(b, 0, n)); var id = Encoding.ASCII.GetBytes("kvn" + Guid.NewGuid().ToString("N")[..8]);
        await s.WriteAsync(new byte[] { 0x10, (byte)(12 + id.Length), 0, 4, (byte)'M', (byte)'Q', (byte)'T', (byte)'T', 4, 2, 0, 0, 0, (byte)id.Length }.Concat(id).ToArray(), cts.Token); await s.ReadExactlyAsync(b.AsMemory(0, 4), cts.Token); Assert.Equal((0x20, 0), (b[0], b[3]));
        var heard = s.ReadAsync(b, cts.Token).AsTask(); var clock = System.Diagnostics.Stopwatch.StartNew(); await Task.WhenAny(heard, Task.Delay(TimeSpan.FromSeconds(660), cts.Token)); Assert.False(heard.IsCompleted, $"closed after {clock.Elapsed.TotalSeconds:0} s");
        await s.WriteAsync(new byte[] { 0xC0, 0 }, cts.Token); Assert.Equal(2, await heard.WaitAsync(TimeSpan.FromSeconds(20), cts.Token)); Assert.Equal(0xD0, b[0]);
    }

    sealed class Answers(bool now) : Kvn.Core.IDialogs
    {
        public readonly List<string> Asked = new(); public Task<bool> Confirm(string t, string x, string o) => Task.FromResult(false); public Task<bool> Confirm(string t, string x, string o, string other) { Asked.Add(x); return Task.FromResult(now); }
        public Task<bool> Edit(string t, object v, string o) => Task.FromResult(true); public Task Details(Kvn.Core.DetailsVM vm) => Task.CompletedTask;
    }
    /// The whole program on a real server: a setting changed during a call asks once, «Когда станет тихо» cuts nothing and the setting comes by itself after a quiet minute.
    [RealCoreFact]
    public async Task A_setting_changed_during_a_call_asks_and_comes_after_a_quiet_minute()
    {
        var (_, _, real) = await RaceRig.BeginAsync(); var data = Path.Combine(Path.GetTempPath(), "kvn-ask-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(data); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data); Environment.SetEnvironmentVariable("KVN_CORE_DIR", RealCoreFactAttribute.CoreDir); var asks = new Answers(now: false); { var paths = new AppPaths(AppContext.BaseDirectory, data); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json")); }
        var vm = new Kvn.Core.MainVM(a => a(), persist: false) { Dialogs = asks }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(240)); var said = new List<string>(); vm.Notify += said.Add;
        try
        {
            vm.Cfg.Tun = false; vm.Cfg.SystemProxy = false; Assert.True(await vm.PasteAsync(real.Link)); var up = DateTime.UtcNow.AddSeconds(60); vm.ConnectCmd.Execute(null); while (!vm.IsOn && DateTime.UtcNow < up) await Task.Delay(300, cts.Token); Assert.True(vm.IsOn, string.Join(" | ", said)); int port = int.Parse(vm.ProxyHttpText.Split(':')[^1]);
            await using (var call = await OpenCall.BeginAsync(port, cts.Token, heavy: true))
            {
                await Task.Delay(TimeSpan.FromSeconds(25), cts.Token); foreach (var on in new[] { true, false, true }) vm.Cfg.SetMasking(vm.Cfg.MaskingValue() with { Enabled = on }); await Task.Delay(3000, cts.Token);
                Assert.Single(asks.Asked); Assert.Contains("через VPN идут данные", asks.Asked[0]); Assert.True(vm.ApplyWaits, string.Join(" | ", said)); Assert.Equal("", call.Ended);
            }
            while (vm.ApplyWaits) await Task.Delay(500, cts.Token); while (!vm.IsOn) await Task.Delay(300, cts.Token); Assert.Single(asks.Asked);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    /// The hourly refresh changed the selected server: the restart waits while something goes on and comes after a quiet minute; a connection that ended meanwhile needs none.
    [RealCoreFact]
    public async Task A_restart_the_refresh_asks_for_waits_for_a_quiet_minute()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); var line = lib.AddLink(real.Link); await using var rig = RaceRig.Of(lib, paths, new SupervisorSettings()); rig.Sup.QuietPoll = TimeSpan.FromSeconds(1); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(260));
        await rig.Sup.ConnectAsync(line, TunnelMode.Proxy, ct: cts.Token); Task<bool> wait; await using (var call = await OpenCall.BeginAsync(rig.Svc.HttpPort, cts.Token, heavy: true)) { wait = rig.Sup.WhenQuietAsync(cts.Token); await Task.Delay(TimeSpan.FromSeconds(75), cts.Token); Assert.False(wait.IsCompleted, rig.Lines); Assert.Equal("", call.Ended); }
        Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(110), cts.Token)); var again = rig.Sup.WhenQuietAsync(cts.Token); if (!again.IsCompleted) await rig.Sup.DisconnectAsync(); Assert.True(await again || rig.Svc.State != LinkState.On);
    }

    /// A talk with a public STUN server over the SOCKS port, 20 packets a second, as a call.
    sealed class UdpTalk : IAsyncDisposable
    {
        readonly TcpClient _control = new(); readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0)); readonly CancellationTokenSource _stop = new(); Task _run = Task.CompletedTask; int _came; public int Answers => Volatile.Read(ref _came);
        public static async Task<UdpTalk> BeginAsync(int socksPort, CancellationToken ct)
        {
            var t = new UdpTalk(); await t._control.ConnectAsync("127.0.0.1", socksPort, ct); var s = t._control.GetStream(); await s.WriteAsync(new byte[] { 5, 1, 0 }, ct); var b = new byte[64]; await s.ReadExactlyAsync(b.AsMemory(0, 2), ct);
            await s.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, ct); await s.ReadExactlyAsync(b.AsMemory(0, 10), ct); Assert.Equal(0, b[1]); var relay = new IPEndPoint(IPAddress.Loopback, (b[8] << 8) | b[9]);
            var stun = (await Dns.GetHostAddressesAsync("stun.cloudflare.com", AddressFamily.InterNetwork, ct))[0].GetAddressBytes(); var ask = new byte[30]; ask[3] = 1; stun.CopyTo(ask, 4); ask[8] = 3478 >> 8; ask[9] = 3478 & 255; ask[11] = 1; new byte[] { 0x21, 0x12, 0xA4, 0x42 }.CopyTo(ask, 14);
            var speaks = Task.Run(async () => { try { while (true) { Random.Shared.NextBytes(ask.AsSpan(18)); await t._udp.SendAsync(ask, relay, t._stop.Token); await Task.Delay(50, t._stop.Token); } } catch (OperationCanceledException) { } });
            var hears = Task.Run(async () => { try { while (true) { await t._udp.ReceiveAsync(t._stop.Token); Interlocked.Increment(ref t._came); } } catch (OperationCanceledException) { } }); t._run = Task.WhenAll(speaks, hears); return t;
        }
        public async ValueTask DisposeAsync() { if (_stop.IsCancellationRequested) return; _stop.Cancel(); await _run; _udp.Dispose(); _control.Dispose(); }
    }

    /// One connection through the proxy that goes on and on, like a call: a small request every quarter of a second to a site that keeps the connection. `heavy`: a bigger answer, about the traffic of a voice call.
    sealed class OpenCall : IAsyncDisposable
    {
        readonly TcpClient _tcp = new(); readonly CancellationTokenSource _stop = new(); Task _run = Task.CompletedTask; public volatile int Answers; public volatile string Ended = "";
        public static async Task<OpenCall> BeginAsync(int proxyPort, CancellationToken ct, bool heavy = false)
        {
            var c = new OpenCall(); await c._tcp.ConnectAsync("127.0.0.1", proxyPort, ct); var s = c._tcp.GetStream(); await s.WriteAsync(Encoding.ASCII.GetBytes("CONNECT www.gstatic.com:80 HTTP/1.1\r\nHost: www.gstatic.com:80\r\n\r\n"), ct);
            var buffer = new byte[65536]; int n = await s.ReadAsync(buffer, ct); Assert.Contains(" 200", Encoding.ASCII.GetString(buffer, 0, n)); var ask = Encoding.ASCII.GetBytes($"GET {(heavy ? "/images/branding/googlelogo/1x/googlelogo_color_272x92dp.png" : "/generate_204")} HTTP/1.1\r\nHost: www.gstatic.com\r\n\r\n");
            c._run = Task.Run(async () =>
            {
                try { while (!c._stop.IsCancellationRequested) { await s.WriteAsync(ask, c._stop.Token); int got = await s.ReadAsync(buffer, c._stop.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(15)); if (got == 0) { c.Ended = "closed"; return; } c.Answers++; await Task.Delay(250, c._stop.Token); } }
                catch (OperationCanceledException) { } catch (Exception e) { c.Ended = e.GetType().Name; }
            }); return c;
        }
        public async ValueTask DisposeAsync() { _stop.Cancel(); await _run; _tcp.Dispose(); _stop.Dispose(); }
    }

    /// Owner 2026-12-31: «системы должны даже короткие обрывы находить». A real VLESS line whose road is cut for 3, 7 and 15 seconds under a talk with a public STUN server: the core tells one break of every step (the network may add a short one of its own), and a time nobody talks tells nothing. Thirty seconds are left to the test of the core: a real server may close the connection meanwhile.
    [RealCoreFact]
    public async Task Short_breaks_of_a_real_line_are_counted_one_of_each_step()
    {
        var (lib, paths, real) = await RaceRig.BeginAsync(); using var road = new RecoveringListener(real.Server, real.Port) { Forward = true }; var line = lib.AddLink(RaceRig.At(real, road.Port)); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(200));
        await svc.ConnectAsync(line, TunnelMode.Proxy, cts.Token); Assert.Equal(LinkState.On, svc.State); await svc.LinePausesAsync(line, false, cts.Token);
        await using var talk = await UdpTalk.BeginAsync(svc.SocksPort, cts.Token);
        await Task.Delay(8000, cts.Token); Assert.True(talk.Answers > 40, $"the line does not carry the talk: {talk.Answers} answers");
        foreach (var seconds in new[] { 3, 7, 15 }) { road.Hush = true; await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token); road.Hush = false; await Task.Delay(8000, cts.Token); }
        var said = await svc.LinePausesAsync(line, false, cts.Token); await talk.DisposeAsync(); Assert.NotNull(said); Assert.True(said!.Step[0] is 1 or 2 && said.Step.Skip(1).SequenceEqual(new[] { 1, 1, 0 }), said.ToString() + " " + string.Join(',', said.Step)); Assert.Equal(said.Count, said.UdpOnly); Assert.Equal(0, said.Broken); Assert.InRange(said.LongestMs, 14_000, 19_000); Assert.InRange(said.WatchedSec, 45, 75);
        await Task.Delay(3000, cts.Token); Assert.True(await svc.LinePausesAsync(line, false, cts.Token) is null or { Count: 0 });
    }

    /// The two single-route refreshes of the subscription menu (owner via vpnbot 2026-12-11: the old app had «Обновить напрямую / через прокси») on the REAL subscription address of the test person (KVN_SUB_URL_FILE, never
    /// printed) with a REAL connected line: «только через VPN» is answered through the core's HTTP inbound, «только напрямую» goes around the tunnel although it is up. Without the address file: unproven here, not faked.
    [RealCoreFact]
    public async Task A_subscription_refreshed_for_one_route_is_fetched_over_that_route_only()
    {
        var file = Environment.GetEnvironmentVariable("KVN_SUB_URL_FILE"); if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;
        var url = File.ReadAllText(file).Trim(); var host = new Uri(url).Host;
        var d = Path.Combine(Path.GetTempPath(), "kvn-subroute-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await RealLibraryAsync(paths.StateFile);
        var sub = await lib.AddSubscriptionAsync("маршрут", url, 0);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, SubscriptionHosts = () => new[] { host } };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(300));
        // a real line of the live subscription that carries HTTPS right now (lines come and go): the first of them that answers
        int tried = 0; bool carries = false; var why = new List<string>();
        foreach (var line in lib.State.Servers.Where(s => s.SubscriptionId == sub.Id).Take(8))   // the lines the live subscription gives today (the frozen capture's keys may be revoked)
        {
            tried++; await svc.ConnectAsync(line, TunnelMode.Proxy, cts.Token); if (svc.State != LinkState.On) continue;
            using var probe = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(10) };
            try { carries = (await probe.GetAsync("https://www.gstatic.com/generate_204", cts.Token)).StatusCode == HttpStatusCode.NoContent; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { why.Add(e.GetBaseException().Message); }
            try { why.Add("http " + (int)(await probe.GetAsync("http://example.com/", cts.Token)).StatusCode); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { why.Add("http " + e.GetBaseException().Message); }
            if (carries) break; await svc.DisconnectAsync();
        }
        Assert.True(carries, $"none of {tried} real lines of the live subscription carries HTTPS now (it gave {lib.State.Servers.Count(x => x.SubscriptionId == sub.Id)}): {string.Join(" | ", why.Distinct())}");
        var routes = new List<string>(); lib.Fetched += f => { lock (routes) routes.Add(f.Route); };
        var viaVpn = await lib.UpdateSubscriptionAsync(sub.Id, svc.HttpPort, FetchMode.Proxy, force: true, cts.Token);
        var direct = await lib.UpdateSubscriptionAsync(sub.Id, svc.HttpPort, FetchMode.Direct, force: true, cts.Token);
        lock (routes) { Assert.Equal(2, routes.Count); Assert.Equal("tunnel", routes[0]); Assert.Contains(routes[1], new[] { "direct", "bypass" }); }
        Assert.True(lib.State.Servers.Count(x => x.SubscriptionId == sub.Id) > 0);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-subroute.log"), $"{DateTime.UtcNow:O} lines tried={tried} routes={string.Join(",", routes)} servers={lib.State.Servers.Count(x => x.SubscriptionId == sub.Id)} vpn={viaVpn.Message} direct={direct.Message}\n");
        // asked through the VPN with no VPN: refused at once with a reason, nothing fetched directly behind the person's back
        await svc.DisconnectAsync(); var before = routes.Count;
        var refused = await Assert.ThrowsAnyAsync<SubscriptionFetchException>(() => lib.UpdateSubscriptionAsync(sub.Id, 0, FetchMode.Proxy, force: true, cts.Token));
        Assert.Equal(before, routes.Count); Assert.False(string.IsNullOrWhiteSpace(refused.Message));
    }

    [RealCoreFact]
    public async Task A_connect_that_fails_goes_on_with_another_line_at_most_three_lines_per_click()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-sf-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await RealLibraryAsync(paths.StateFile); var awg = lib.State.Servers.First(s => s.Scheme is "awg" or "wireguard" or "amnezia" || ConnectionSupervisor.IsUdp(s) && s.Scheme != "hysteria2" && s.Scheme != "hy2");
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { SameServerDelay = TimeSpan.FromMilliseconds(500), NetworkPoll = TimeSpan.FromMinutes(5) };
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(l); }; using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(170));
        await sup.ConnectAsync(awg, TunnelMode.Proxy, ct: cts.Token);   // the real AmneziaWG node of the test person: when it does not come up the connect goes on, when it does the click simply works
        Assert.Equal(LinkState.On, svc.State); string[] lines; lock (log) lines = log.ToArray();
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), (lines.Any(l => l.Contains("[start-fallback]")) ? "start fallback used: " + lines.First(l => l.Contains("[start-fallback]")) : "the first line came up, no fallback") + "\n");
        if (svc.Current!.Id != awg.Id) { Assert.Contains(lines, l => l.Contains("[start-fallback]")); Assert.True(sup.Book.InBackoff(awg.Id, DateTime.UtcNow)); }
        using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
        Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token)); await sup.DisconnectAsync();
    }

    [RealCoreFact]
    public async Task Two_quick_picks_leave_only_the_last_one_running_and_never_say_already_connected()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-sup2-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d);
        var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = await RealLibraryAsync(paths.StateFile); var vless = lib.State.Servers.Where(s => s.Scheme == "vless").Take(2).ToList(); var hy = lib.State.Servers.First(s => s.Scheme == "hysteria2");
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings()) { SameServerDelay = TimeSpan.FromMilliseconds(500), NetworkPoll = TimeSpan.FromMinutes(5) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        await sup.ConnectAsync(vless[1], TunnelMode.Proxy, ct: cts.Token); Assert.Equal(LinkState.On, svc.State);   // the second real node is the start, the first one (the one the other tests carry a page through) is the last pick
        // the person clicks a Hysteria2 server (a restart switch) and, 300 ms later, another one: the first must give way, the second must end up connected
        var first = sup.SwitchAsync(hy, TunnelMode.Proxy, ct: cts.Token); await Task.Delay(300, cts.Token); var second = sup.SwitchAsync(vless[0], TunnelMode.Proxy, ct: cts.Token);
        try { await first; } catch (OperationCanceledException) { }   // the superseded one is cancelled, never an «already connected» failure
        await second;
        Assert.Equal(LinkState.On, svc.State); Assert.Equal(vless[0].Id, svc.Current!.Id);
        using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(25) };
        Assert.Contains("Example Domain", await http.GetStringAsync("http://example.com/", cts.Token));
        await sup.DisconnectAsync();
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
        // the NaiveProxy subscription of the test person (vpnbot /naive/v1/, 2026-12-03), when the file has it; KVN_PREPARE_SELECT=naive selects its first line, so an AutoConnect run connects through a real naive server
        if (root.TryGetProperty("naive_subscription_url", out var naive) && naive.GetString() is { Length: > 0 } naiveUrl) await lib.AddSubscriptionAsync("Test NaiveProxy", naiveUrl);
        if (Environment.GetEnvironmentVariable("KVN_PREPARE_SELECT") is { Length: > 0 } scheme && lib.State.Servers.FirstOrDefault(s => s.Scheme == scheme && s.SubscriptionId.Length > 0) is { } pick) lib.Select(pick.Id);
        lib.Flush();   // the state is written in the background: without it the process ends before the last subscription is on disk
        File.WriteAllText(Path.Combine(dir, "prepared.txt"), $"subscriptions {lib.State.Subscriptions.Count}, servers {lib.State.Servers.Count}, service subscriptions {lib.State.Subscriptions.Count(x => x.Service)}, naive ids {lib.State.Subscriptions.Where(x => x.Name == "Test NaiveProxy").Sum(x => x.ServerIds.Count)}, selected {lib.State.Servers.FirstOrDefault(s => s.Id == lib.State.SelectedServerId)?.Scheme ?? "none"}");
    }
}

/// Real Task Scheduler on the VM; creating a task with the highest rights needs an elevated process, so it runs through tools/win10_admin_test.sh.
public sealed class AdminFactAttribute : FactAttribute
{
    public static bool Admin => new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    public AdminFactAttribute() { if (!Admin) Skip = "UNPROVEN in this run: needs an elevated process (tools/win10_admin_test.sh)"; }
}

public class AutostartTests
{
    [Fact]
    public void The_task_description_names_this_user_the_highest_rights_and_the_tray_start()
    {
        var xml = Autostart.BuildTaskXml(new Autostart.Target(@"C:\Apps\Zapret KVN\ZapretKVN.exe", "--tray", @"C:\Apps\Zapret KVN"), @"PC\privacy & co");
        var doc = System.Xml.Linq.XDocument.Parse(xml); string V(string n) => doc.Descendants().First(e => e.Name.LocalName == n).Value;
        Assert.Equal("HighestAvailable", V("RunLevel")); Assert.Equal(@"PC\privacy & co", V("UserId")); Assert.Equal(@"C:\Apps\Zapret KVN\ZapretKVN.exe", V("Command")); Assert.Equal("--tray", V("Arguments")); Assert.Equal("PT0S", V("ExecutionTimeLimit"));
        Assert.Equal(@"C:\R&D <x>\ZapretKVN.exe", Autostart.CommandOf(Autostart.BuildTaskXml(new Autostart.Target(@"C:\R&D <x>\ZapretKVN.exe", "--tray", @"C:\R&D <x>"), "u"))); Assert.Null(Autostart.CommandOf("<Task />"));
        Assert.DoesNotContain("ZapretKVN Autostart<", xml);   // the Python app's own task is never touched: this one has its own name
        Assert.NotEqual("ZapretKVN Autostart", Autostart.TaskName);
    }

    [AdminFact]
    public void The_scheduled_task_is_created_found_repaired_after_a_move_and_removed()
    {
        var here = new Autostart.Target(Path.Combine(AppContext.BaseDirectory, "ZapretKVN.exe"), "--tray", AppContext.BaseDirectory);
        try
        {
            Autostart.Disable(); Assert.False(Autostart.IsRegistered());
            Autostart.Enable(here); Assert.True(Autostart.IsRegistered()); Assert.Equal(here.Executable, Autostart.RegisteredCommand(), ignoreCase: true);
            // The portable folder moved: the next start finds the task pointing at the old place and fixes it.
            var moved = new Autostart.Target(Path.Combine(Path.GetTempPath(), "moved", "ZapretKVN.exe"), "--tray", Path.Combine(Path.GetTempPath(), "moved"));
            Autostart.Repair(true, moved); Assert.Equal(moved.Executable, Autostart.RegisteredCommand(), ignoreCase: true);
            Autostart.Repair(false, moved); Assert.False(Autostart.IsRegistered());
            // A portable copy beside an installed one: its start leaves the installed copy's task alone, whatever its own setting says; the switch in its settings takes the task over.
            var installed = new Autostart.Target(Environment.ProcessPath!, "--tray", Path.GetDirectoryName(Environment.ProcessPath)!); Autostart.Enable(installed);
            Autostart.Repair(false, moved); Autostart.Repair(true, moved); Autostart.Apply(false, moved); Assert.Equal(installed.Executable, Autostart.RegisteredCommand(), ignoreCase: true);
            Autostart.Apply(true, moved); Assert.Equal(moved.Executable, Autostart.RegisteredCommand(), ignoreCase: true);
        }
        finally { Autostart.Disable(); }
    }
}

[Collection("RealCores")]
public class PingTests
{
    static AppPaths Paths() { var d = Path.Combine(Path.GetTempPath(), "kvn-ping-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; }
    static async Task<Library> LibAsync(AppPaths paths)
    {
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService());
        foreach (var source in new[] { "vless", "hysteria2" }) { using var srv = new RealBodyServer(RealData.Body(source)); await lib.AddSubscriptionAsync(source, srv.Url); }
        lib.AddLink(RealData.Text("awg.conf")); return lib;
    }
    static LatencyProbe Probe(AppPaths p, out BootstrapDns dns) { dns = new BootstrapDns(Path.Combine(p.DataDirectory, "bootstrap-dns.json")); return new LatencyProbe(new CoreBundle(p.CoreDirectory), Path.Combine(p.DataDirectory, "speedtest"), dns); }

    [RealCoreFact]
    public async Task Real_servers_are_measured_through_their_own_core_and_AmneziaWG_is_said_to_need_a_connection()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _); var report = new List<string>();
        foreach (var scheme in new[] { "vless", "hysteria2" })
        {
            var node = PlanNode.From(lib.State.Servers.First(s => s.Scheme == scheme).ToImported(), "x"); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var r = await probe.ProbeNodeAsync(node, ct: cts.Token);
            Assert.True(r.State == ProbeResult.Ok, $"{scheme}: {r.State} {r.Reason}"); Assert.InRange(r.PingMs!.Value, 1, 5000); report.Add($"{scheme} {r.PingMs} ms");
        }
        var awg = PlanNode.From(lib.State.Servers.First(s => s.Scheme is "awg" or "wireguard").ToImported(), "awg");
        var ra = await probe.ProbeNodeAsync(awg); Assert.Equal(ProbeResult.Unmeasured, ra.State); Assert.Contains("только подключением", ra.Reason);
        await Task.Delay(500); Assert.Equal(0, new[] { "xray-speedtest", "hysteria-speedtest", "sing-box-speedtest" }.SelectMany(System.Diagnostics.Process.GetProcessesByName).Count());   // no temporary core outlives its measurement
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "ping: " + string.Join(", ", report) + Environment.NewLine);
    }

    [RealDataFact]
    public async Task The_policy_judges_the_real_servers_by_their_protocol_and_by_whether_a_tunnel_is_up()
    {
        var lib = await LibAsync(Paths());
        PlanNode Node(params string[] schemes) => PlanNode.From(lib.State.Servers.First(s => schemes.Contains(s.Scheme)).ToImported(), "x");
        var vless = Node("vless"); foreach (bool tunnel in new[] { false, true }) Assert.True(ProbePolicy.Judge(vless, tunnel).Measurable, "a TCP server is measurable with or without a tunnel");
        var hy = Node("hysteria2", "hy2"); Assert.True(ProbePolicy.Judge(hy, viaTunnel: false).Measurable);
        Assert.True(ProbePolicy.Judge(hy, viaTunnel: true, relay: true).Measurable, "Hysteria2 is checked through a live tunnel by the gasket relay (its relay config keeps the password since 2026-12-01)");
        var refused = ProbePolicy.Judge(hy, viaTunnel: true); Assert.False(refused.Measurable); Assert.Equal(Refusal.UdpViaTunnel, refused.Why); Assert.Contains("через туннель", refused.Reason);
        var awg = Node("awg", "wireguard"); foreach (bool tunnel in new[] { false, true }) { var v = ProbePolicy.Judge(awg, tunnel); Assert.False(v.Measurable); Assert.Equal(Refusal.ConnectOnly, v.Why); Assert.Contains("только подключением", v.Reason); }
    }

    /// The owner's journal of 2026-12-01: six selected Hysteria2 servers were «checked» with a tunnel up, each waited 10-20 s of pause only to be turned down by a rule (no connection is made for it), and the screen said nothing.
    [RealDataFact]
    public async Task Servers_that_a_rule_turns_down_without_a_connection_do_not_wait_for_the_pause_and_the_reason_is_reported_for_each()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _);
        var hysteria = lib.State.Servers.Where(s => s.Scheme is "hysteria2" or "hy2").Take(4).ToList(); Assert.True(hysteria.Count >= 3, "the real subscription holds several Hysteria2 servers");
        var awg = lib.State.Servers.First(s => s.Scheme is "awg" or "wireguard");
        var outcomes = new List<PingOutcome>(); var done = new TaskCompletionSource();
        using var svc = new PingService(probe, () => null, pause: () => TimeSpan.FromSeconds(4), viaTunnelPort: () => 1);   // a tunnel is "up": its port is only used to decide, no request is ever sent to it
        svc.Measured += o => { lock (outcomes) outcomes.Add(o); };
        int want = hysteria.Count + 1; svc.Progress += (_, _, finished) => { if (finished) done.TrySetResult(); };
        var watch = System.Diagnostics.Stopwatch.StartNew(); svc.Request(hysteria.Append(awg));
        await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{want} servers turned down by a rule took {watch.Elapsed.TotalSeconds:0.0} s: the 4 s pause must not apply to them");
        Assert.Equal(want, outcomes.Count); Assert.All(outcomes, o => Assert.Equal(ProbeResult.Unmeasured, o.Result.State));
        Assert.Equal(hysteria.Count, outcomes.Count(o => o.Result.Reason.Contains("через туннель"))); Assert.Equal(1, outcomes.Count(o => o.Result.Reason.Contains("только подключением")));
    }

    [RealCoreFact]
    public async Task Real_servers_speed_is_measured_by_a_real_download_through_their_own_core_and_a_pass_skips_what_needs_a_connection()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _);
        var servers = new[] { "vless", "hysteria2", "awg" }.Select(scheme => lib.State.Servers.First(s => s.Scheme == scheme || (scheme == "awg" && s.Scheme == "wireguard"))).ToList();
        var measured = new List<SpeedOutcome>(); var skipped = new List<(string Id, string Why)>(); var percents = new List<int>(); int progressFinished = 0;
        using var svc = new SpeedService(probe, pause: () => TimeSpan.FromMilliseconds(100));
        svc.Measured += o => { lock (measured) measured.Add(o); }; svc.Skipped += (id, why) => { lock (skipped) skipped.Add((id, why)); }; svc.Percent += (_, p) => { lock (percents) percents.Add(p); }; svc.Progress += (_, _, finished) => { if (finished) Interlocked.Increment(ref progressFinished); };
        Assert.True(svc.Start(servers.Select(s => (s.Id, PlanNode.From(s.ToImported(), s.Id), ""))));
        Assert.False(svc.Start(servers.Select(s => (s.Id, PlanNode.From(s.ToImported(), s.Id), ""))), "a second pass must not start while one runs");
        var deadline = DateTime.UtcNow.AddSeconds(150); while (DateTime.UtcNow < deadline && svc.Busy) await Task.Delay(300);
        Assert.False(svc.Busy, "the pass must finish"); Assert.Equal(1, progressFinished);
        Assert.Equal(2, measured.Count); Assert.Single(skipped); Assert.Contains("только подключением", skipped[0].Why);
        var report = new List<string>();
        foreach (var o in measured) { var scheme = servers.First(s => s.Id == o.ServerId).Scheme; Assert.True(o.Result.State == ProbeResult.Ok && o.Result.Mbps > 0, $"{scheme}: {o.Result.State} {o.Result.Reason}"); report.Add($"{scheme} {o.Result.Mbps:0.0} MB/s"); }
        Assert.Contains(100, percents); Assert.Contains(percents, p => p is > 0 and < 100);   // the row shows progress while the download runs
        await Task.Delay(500); Assert.Equal(0, new[] { "xray-speedtest", "hysteria-speedtest", "sing-box-speedtest" }.SelectMany(System.Diagnostics.Process.GetProcessesByName).Count());
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "speed: " + string.Join(", ", report) + Environment.NewLine);
    }

    [RealDataFact]
    public async Task Diagnostic_the_structure_of_a_real_Hysteria2_client_config_names_only()
    {
        var lib = await LibAsync(Paths()); var node = PlanNode.From(lib.State.Servers.First(s => s.Scheme is "hysteria2" or "hy2").ToImported(), "x");
        var config = LatencyProbe.HysteriaConfig(node, 12345, node.Server, new[] { "192.0.2.1" });
        static IEnumerable<string> Names(System.Text.Json.Nodes.JsonNode? n, string path) { if (n is System.Text.Json.Nodes.JsonObject o) foreach (var (k, v) in o) { if (v is System.Text.Json.Nodes.JsonObject) foreach (var x in Names(v, path + k + ".")) yield return x; else yield return path + k + "=" + (k is "server" ? "<server>" : k is "sni" ? "<sni>" : v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<bool>(out var b) ? b.ToString() : v is System.Text.Json.Nodes.JsonValue jn && jn.TryGetValue<int>(out var i) ? i.ToString() : "<text>"); } }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "hy2 config: " + string.Join(", ", Names(config, "")) + " | link-params: " + string.Join(",", new Uri(node.Link.Trim()).Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')[0])) + Environment.NewLine);
    }

    [RealCoreFact]
    public async Task Diagnostic_every_real_naive_test_key_checked_directly_by_the_new_probe_names_only()
    {
        var paths = Paths(); var probe = Probe(paths, out _); var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"); var report = new List<string>();
        foreach (var file in Directory.GetFiles(dir, "kvn-test-naive-*").OrderBy(f => f))
        {
            var text = File.ReadAllText(file).Trim(); string name = Path.GetFileName(file)["kvn-test-naive-".Length..];
            try
            {
                var node = PlanNode.From(Kvn.Import.LinkParser.ParseSingle(text), "n"); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var r = await probe.ProbeNodeAsync(node, ct: cts.Token);
                report.Add($"{name}: {r.State} {r.PingMs} ms {(r.State == ProbeResult.Ok ? "" : r.Reason[..Math.Min(70, r.Reason.Length)])}");
            }
            catch (Exception e) when (e is Kvn.Import.LinkParseException or ArgumentException or FormatException) { report.Add($"{name}: not a key ({e.GetType().Name})"); }
        }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "naive keys: " + string.Join(" | ", report) + Environment.NewLine);
        Assert.Contains(report, l => l.Contains(": ok "));
    }

    /// Does the live tunnel carry UDP through its SOCKS port at all? A real DNS query (SOCKS5 UDP ASSOCIATE, RFC 1928) to a public resolver, through a real tunnel: the basis of the relay for Hysteria2.
    [RealCoreFact]
    public async Task The_live_tunnel_carries_UDP_through_its_SOCKS_port()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var vless = PlanNode.From(lib.State.Servers.First(s => s.Scheme == "vless").ToImported(), "x");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-udp-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, vless, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)); await session.StartAsync(plan, cts.Token);
        try
        {
            using var control = new System.Net.Sockets.TcpClient(); await control.ConnectAsync("127.0.0.1", session.SocksPort, cts.Token); var stream = control.GetStream();
            await stream.WriteAsync(new byte[] { 5, 1, 0 }, cts.Token); var buf = new byte[262]; Assert.Equal(2, await stream.ReadAsync(buf.AsMemory(0, 2), cts.Token)); Assert.Equal(0, buf[1]);   // no authentication
            await stream.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 }, cts.Token); int n = await stream.ReadAsync(buf.AsMemory(0, 10), cts.Token); Assert.True(n == 10 && buf[1] == 0, $"UDP ASSOCIATE refused: reply {buf[1]}");
            int relayPort = (buf[8] << 8) | buf[9]; using var udp = new System.Net.Sockets.UdpClient(); udp.Connect("127.0.0.1", relayPort);
            var query = new byte[] { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 1, 0, 1 };
            var datagram = new byte[] { 0, 0, 0, 1, 1, 1, 1, 1, 0, 53 }.Concat(query).ToArray(); string outcome = "no reply";
            for (int attempt = 0; attempt < 3 && outcome == "no reply"; attempt++)
            {
                await udp.SendAsync(datagram, cts.Token); var reply = udp.ReceiveAsync(cts.Token).AsTask(); if (await Task.WhenAny(reply, Task.Delay(3000, cts.Token)) == reply) { var data = reply.Result.Buffer; outcome = data.Length > 10 + 12 && data[10] == 0x12 && data[11] == 0x34 ? "dns answer" : "other reply"; }
            }
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "udp through the tunnel: " + outcome + Environment.NewLine);
            Assert.Equal("dns answer", outcome);
        }
        finally { await session.StopAsync(); }
    }

    /// Owner 2026-12-01: "why can't we? we need to make it work". A REAL tunnel (a real VLESS server) is up; a real Hysteria2 server and a real NaiveProxy server are checked THROUGH it, each by its own native core and a gasket relay that
    /// carries the core's UDP or TCP through the tunnel's SOCKS port. The number is the real round trip of the native core (handshake and a request), and no temporary core outlives its measurement. The Naive key is a private file, never printed.
    [RealCoreFact]
    public async Task NaiveProxy_and_Hysteria2_are_measured_by_their_own_cores_directly_and_through_a_live_tunnel_by_a_gasket_relay()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _);
        var vless = PlanNode.From(lib.State.Servers.First(s => s.Scheme == "vless").ToImported(), "x"); var hysteria = lib.State.Servers.Where(s => s.Scheme is "hysteria2" or "hy2").Select(s => PlanNode.From(s.ToImported(), s.Id)).ToList();
        var naiveFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kvn-test-naive-rufristal-key"); PlanNode? naive = null;
        if (File.Exists(naiveFile)) { var imported = Kvn.Import.LinkParser.ParseSingle(File.ReadAllText(naiveFile).Trim()); naive = PlanNode.From(imported, "naive"); }
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-relay-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, vless, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(240)); await session.StartAsync(plan, cts.Token);
        var report = new List<string>(); int measured = 0, hy2Through = 0;
        try
        {
            Assert.True(session.SocksPort > 0 && session.HttpPort > 0);
            foreach (var h in hysteria.Take(3))
            {
                var direct = await probe.ProbeNodeAsync(h, ct: cts.Token); report.Add($"hy2 DIRECT (control): {direct.State} {direct.PingMs} ms {direct.Reason}");
                var r = await probe.ProbeNodeAsync(h, ct: cts.Token, viaPort: session.HttpPort, viaSocksPort: session.SocksPort); report.Add($"hy2 through the tunnel: {r.State} {r.PingMs} ms, leg {r.LegMs} ms {r.Reason}"); if (r.State == ProbeResult.Ok) Assert.True(r.LegMs > 0, "the active line's trip was not measured beside a Hysteria2 check: " + string.Join("; ", report));
                if (direct.State == ProbeResult.Ok) { Assert.True(r.State == ProbeResult.Ok && r.ViaTunnel, "Hysteria2 that answers directly must answer through the live tunnel by its own core and the relay (it got the decoy page while the relay dropped the password): " + r.State + " " + r.Reason + " || " + string.Join("; ", report)); hy2Through++; }
            }
            Assert.True(hy2Through > 0 || hysteria.Count == 0, "no real Hysteria2 server was measured through the tunnel: " + string.Join("; ", report));
            if (naive is not null)
            {
                var nd = await probe.ProbeNodeAsync(naive, ct: cts.Token); report.Add($"naive DIRECT (control): {nd.State} {nd.PingMs} ms {nd.Reason}");
                Assert.True(nd.State == ProbeResult.Ok, "NaiveProxy checked directly (no tunnel) by its own core: " + nd.State + " " + nd.Reason); Assert.InRange(nd.PingMs!.Value, 1, 20000);
                var r = await probe.ProbeNodeAsync(naive, ct: cts.Token, viaPort: session.HttpPort, viaSocksPort: session.SocksPort); report.Add($"naive via relay: {r.State} {r.PingMs} ms, leg {r.LegMs} ms {r.Reason}");
                Assert.True(r.State == ProbeResult.Ok, "NaiveProxy through the tunnel: " + r.State + " " + r.Reason + " || " + string.Join("; ", report)); Assert.True(r.ViaTunnel); Assert.True(r.LegMs > 0, "the active line's ping was not measured beside a NaiveProxy check: " + string.Join("; ", report));
            }
        }
        finally { await session.StopAsync(); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "relay: " + string.Join(" | ", report.Select(r => r.Length > 160 ? r[..160] : r).Select(r => r.Replace('\n', ' ').Replace('\r', ' '))) + Environment.NewLine); }
        await Task.Delay(700); Assert.Equal(0, new[] { "xray-speedtest", "hysteria-speedtest", "sing-box-speedtest", "sing-box-relay", "naive-speedtest" }.SelectMany(System.Diagnostics.Process.GetProcessesByName).Count());   // no temporary core and no relay outlives its measurement
    }

    /// The owner's PC 2026-12-21: 185 of 230 pings «не ответил через туннель» while connected through NaiveProxy. Were the (free) servers dead, or does the chained path lose live ones? Every server of the real subscription is asked twice, directly and through a
    /// REAL NaiveProxy connection: a server that answers directly must answer through the tunnel too. The counts go to the timings log.
    [RealNaiveFact]
    public async Task One_real_NaiveProxy_key_works_in_every_form_the_import_reads()
    {
        var paths = Paths(); var probe = Probe(paths, out _); var link = File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim(); var key = NaiveKey.Parse(link);
        static string Every(string s) => string.Concat(System.Text.Encoding.UTF8.GetBytes(s).Select(b => $"%{b:X2}"));   // the worst case of a password with special characters: every byte percent-encoded
        var forms = new (string Name, string Text)[]
        {
            ("the key itself", link), ("percent-encoded, no name", $"naive+https://{Every(key.ClientId)}:{Every(key.Secret)}@{key.Host}:{key.Port}"),
            ("config.json", new System.Text.Json.Nodes.JsonObject { ["listen"] = "socks://127.0.0.1:1080", ["proxy"] = key.ProxyUrl }.ToJsonString()),
            ("sing-box outbound", new System.Text.Json.Nodes.JsonObject { ["type"] = "naive", ["tag"] = "n", ["server"] = key.Host, ["server_port"] = key.Port, ["username"] = key.ClientId, ["password"] = key.Secret, ["tls"] = new System.Text.Json.Nodes.JsonObject { ["enabled"] = true, ["server_name"] = key.Host } }.ToJsonString()),
        };
        var report = new List<string>();
        foreach (var (name, text) in forms) { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var r = await probe.ProbeNodeAsync(PlanNode.From(LinkParser.ParseSingle(text), name), ct: cts.Token); report.Add($"{name}: {r.State} {r.PingMs} ms {r.Reason}"); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "naive key forms: " + string.Join(" | ", report) + Environment.NewLine);
        Assert.All(report, l => Assert.Contains($": {ProbeResult.Ok} ", l));
        var wrong = await probe.ProbeNodeAsync(PlanNode.From(LinkParser.ParseSingle($"naive+https://{key.ClientId}:wrong%40password@{key.Host}:{key.Port}"), "wrong")); Assert.NotEqual(ProbeResult.Ok, wrong.State);   // the check can tell a bad key
    }

    [RealNaiveFact]
    public async Task Servers_that_answer_directly_answer_through_a_NaiveProxy_connection_too()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _); var naive = PlanNode.From(LinkParser.ParseSingle(File.ReadAllText(RealCoreTests.NaiveKeyFile!).Trim()), "naive");
        var targets = lib.State.Servers.Where(s => s.Scheme == "vless").Take(40).Select(s => PlanNode.From(s.ToImported(), s.Id)).ToList(); Assert.NotEmpty(targets);
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-nv-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, naive, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(8)); await session.StartAsync(plan, cts.Token);
        var report = new List<string>(); int direct = 0, both = 0, onlyTunnel = 0;
        try
        {
            using var lanes = new SemaphoreSlim(4);
            await Task.WhenAll(targets.Select(async (t, n) =>
            {
                await lanes.WaitAsync(cts.Token);
                try
                {
                    var d = await probe.ProbeNodeAsync(t, ct: cts.Token); var v = await probe.ProbeNodeAsync(t, ct: cts.Token, viaPort: session.HttpPort, viaSocksPort: session.SocksPort);
                    if (d.State == ProbeResult.Ok && v.State != ProbeResult.Ok) v = await probe.ProbeNodeAsync(t, ct: cts.Token, viaPort: session.HttpPort, viaSocksPort: session.SocksPort);   // one lost packet is not a broken path
                    lock (report) { if (d.State == ProbeResult.Ok) { direct++; if (v.State == ProbeResult.Ok) both++; else report.Add($"#{n} direct {d.PingMs} ms, tunnel: {v.Reason}"); } else if (v.State == ProbeResult.Ok) onlyTunnel++; }
                }
                finally { lanes.Release(); }
            }));
        }
        finally { await session.StopAsync(); File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), $"through naive: {targets.Count} asked, {direct} answered directly, {both} of them through the tunnel, {onlyTunnel} only through the tunnel | " + string.Join(" | ", report.Select(r => r.Length > 200 ? r[..200] : r)).Replace('\n', ' ').Replace('\r', ' ') + Environment.NewLine); }
        Assert.True(direct > 0, "no server of the subscription answered directly"); Assert.True(both >= direct * 0.9, $"{both} of {direct} servers that answer directly answered through the tunnel: " + string.Join("; ", report));
    }

    /// Owner 2026-12-02: "let's speed up pings ... if inside the tunnel, delays don't need to be added". A REAL tunnel is up and a whole pass of the real subscription is checked from inside it: the pause (30 s here) is never taken, several checks run side by side,
    /// and nothing is left running afterwards. Outside a tunnel the pause stays (`Servers_that_a_rule_turns_down...` and `One_connection_serves_all_copies...`).
    [RealCoreFact]
    public async Task A_pass_checked_from_inside_a_live_tunnel_takes_no_pause_and_runs_several_checks_at_once()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _);
        var vlessServers = lib.State.Servers.Where(s => s.Scheme == "vless").ToList(); var vless = PlanNode.From(vlessServers[0].ToImported(), "x");
        var targets = vlessServers.Skip(1).Take(8).ToList(); Assert.True(targets.Count >= 4, "the real subscription holds several VLESS servers");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-par-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, vless, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(240)); await session.StartAsync(plan, cts.Token);
        var outcomes = new List<PingOutcome>(); var done = new TaskCompletionSource(); int active = 0, peak = 0; var gate = new ProbeGate();
        try
        {
            using var svc = new PingService(probe, () => null, gate, pause: () => TimeSpan.FromSeconds(30), viaTunnelPort: () => session.HttpPort, viaSocksPort: () => session.SocksPort);
            svc.Measured += o => { lock (outcomes) outcomes.Add(o); }; svc.Progress += (_, _, finished) => { if (finished) done.TrySetResult(); };
            var watch = System.Diagnostics.Stopwatch.StartNew(); svc.Request(targets);
            using var sampler = new CancellationTokenSource(); var sampling = Task.Run(async () => { while (!sampler.IsCancellationRequested) { int n = System.Diagnostics.Process.GetProcessesByName("xray-speedtest").Length; lock (outcomes) peak = Math.Max(peak, n); await Task.Delay(100); } });
            await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(25))); sampler.Cancel(); await sampling;
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), $"{targets.Count} checks from inside the tunnel took {watch.Elapsed.TotalSeconds:0.0} s: the 30 s pause must not apply");
            Assert.Equal(targets.Count, outcomes.Count); Assert.Contains(outcomes, o => o.Result.State == ProbeResult.Ok && o.Result.ViaTunnel);
            Assert.True(peak >= 2, $"the checks ran one at a time (at most {peak} temporary cores at once)");
            Assert.Equal(1, gate.Turn.CurrentCount);   // the turn is given back when the last check of the pass ends
        }
        finally { await session.StopAsync(); }
    }

    /// Owner 2026-12-19: «сделай пинг серверов параллельным», «быстрее» (a pass of 158 servers took 42 minutes with one at a time and a 10-20 s pause). A pass of real VLESS
    /// servers with NO tunnel up: several temporary cores run at once, the starts are still spread by the stagger (never two in one instant), every server is answered and the
    /// turn is given back.
    [RealCoreFact]
    public async Task A_pass_without_a_tunnel_runs_several_checks_at_once_with_staggered_starts()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _);
        var targets = lib.State.Servers.Where(s => s.Scheme == "vless").Take(8).ToList(); Assert.True(targets.Count >= 4, "the real subscription holds several VLESS servers");
        var outcomes = new List<PingOutcome>(); var done = new TaskCompletionSource(); int peak = 0; var gate = new ProbeGate();
        using var svc = new PingService(probe, () => null, gate);
        svc.Measured += o => { lock (outcomes) outcomes.Add(o); }; svc.Progress += (_, _, finished) => { if (finished) done.TrySetResult(); };
        var watch = System.Diagnostics.Stopwatch.StartNew(); svc.Request(targets);
        using var sampler = new CancellationTokenSource(); var sampling = Task.Run(async () => { while (!sampler.IsCancellationRequested) { int n = System.Diagnostics.Process.GetProcessesByName("xray-speedtest").Length; lock (outcomes) peak = Math.Max(peak, n); await Task.Delay(100); } });
        await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(90))); sampler.Cancel(); await sampling;
        Assert.True(done.Task.IsCompleted, $"a pass of {targets.Count} servers did not end in 90 s");
        Assert.Equal(targets.Count, outcomes.Count); Assert.Contains(outcomes, o => o.Result.State == ProbeResult.Ok);
        Assert.True(peak >= 2, $"the checks ran one at a time (at most {peak} temporary cores at once)");
        var starts = gate.Journal().Select(r => r.At).OrderBy(t => t).ToList();
        for (int i = 1; i < starts.Count; i++) Assert.True(starts[i] - starts[i - 1] >= TimeSpan.FromSeconds(ProbeGate.StaggerSeconds.Low - 0.02), $"two starts {(starts[i] - starts[i - 1]).TotalMilliseconds:0} ms apart: the stagger was skipped");
        Assert.Equal(1, gate.Turn.CurrentCount);
        Console.WriteLine($"[parallel-pass] {targets.Count} servers in {watch.Elapsed.TotalSeconds:0.0} s, peak {peak} cores at once");
    }

    [Fact]
    public void The_stagger_between_starts_stays_within_its_bounds()
    {
        var rng = new Random(7); for (int i = 0; i < 1000; i++) { var s = ProbeGate.Stagger(rng).TotalSeconds; Assert.InRange(s, ProbeGate.StaggerSeconds.Low, ProbeGate.StaggerSeconds.High); }
    }

    [Fact]
    public async Task Checks_inside_a_tunnel_share_the_turn_and_a_speed_test_waits_for_all_of_them()
    {
        var gate = new ProbeGate(); await gate.EnterSharedAsync(default); await gate.EnterSharedAsync(default); await gate.EnterSharedAsync(default);
        var speed = gate.Turn.WaitAsync(); await Task.Delay(100); Assert.False(speed.IsCompleted);
        gate.LeaveShared(); gate.LeaveShared(); await Task.Delay(100); Assert.False(speed.IsCompleted); gate.LeaveShared();
        await speed.WaitAsync(TimeSpan.FromSeconds(60)); gate.Turn.Release(); Assert.Equal(1, gate.Turn.CurrentCount);
        // and the other way round: a shared entry waits for a speed test that holds the turn
        await gate.Turn.WaitAsync(); var enter = gate.EnterSharedAsync(default); await Task.Delay(100); Assert.False(enter.IsCompleted); gate.Turn.Release(); await enter.WaitAsync(TimeSpan.FromSeconds(60)); gate.LeaveShared(); Assert.Equal(1, gate.Turn.CurrentCount);
    }

    [RealCoreFact]
    public async Task Real_server_opens_the_known_services_and_the_check_says_so_in_words_that_match_the_numbers()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var node = PlanNode.From(lib.State.Servers.First(s => s.Scheme == "vless").ToImported(), "x");
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-svc-" + Guid.NewGuid().ToString("N")[..8]);
        var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json")); var plan = RuntimePlanner.PlanProxy(doc, node, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        await session.StartAsync(plan, cts.Token); Dictionary<string, ServiceVerdict> verdicts;
        try { verdicts = await ServiceCheck.CheckAllAsync(session.HttpPort, cts.Token); } finally { await session.StopAsync(); }
        Assert.Equal(ServiceCheck.Services.Length, verdicts.Count);
        foreach (var v in verdicts.Values) { Assert.False(string.IsNullOrEmpty(v.Text)); if (v.Code is "ok" or "slow" or "pause") Assert.True(v.TtfbMedianMs > 0, $"{v.Key}: {v.Code} with a median of {v.TtfbMedianMs}"); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-m3-timings.log"), "services: " + ServiceCheck.SummaryText(verdicts.Values.Select(v => (v.Key, v.Code))) + Environment.NewLine);
        Assert.True(verdicts.Values.Count(v => v.Code == "ok") >= 3, "a working server must open at least a few known services: " + string.Join(", ", verdicts.Values.Select(v => $"{v.Key}={v.Code}")));
    }

    [RealCoreFact]
    public async Task One_connection_serves_all_copies_of_a_server_and_a_cancelled_pass_leaves_the_queue_untouched()
    {
        var paths = Paths(); var lib = await LibAsync(paths); var probe = Probe(paths, out _);
        var vless = lib.State.Servers.Where(s => s.Scheme == "vless").Take(3).ToList(); Assert.Equal(3, vless.Count);
        // Two stored copies of one server under different names: the same address, port and settings.
        var copy = new StoredServer { Id = "copy-of-first", Name = "Another name", ProviderName = "Another name", Scheme = vless[0].Scheme, Server = vless[0].Server, Port = vless[0].Port, Link = vless[0].Link, OutboundJson = vless[0].OutboundJson };
        var outcomes = new List<PingOutcome>(); using var svc = new PingService(probe, () => null, pause: () => TimeSpan.FromMilliseconds(50)); svc.Measured += o => { lock (outcomes) outcomes.Add(o); };
        Assert.Equal(2, svc.Request(new[] { vless[0], copy })); Assert.Equal(0, svc.Request(new[] { vless[0] }));   // already waiting: not queued twice
        var deadline = DateTime.UtcNow.AddSeconds(60); while (DateTime.UtcNow < deadline && svc.Busy) await Task.Delay(200);
        Assert.False(svc.Busy); Assert.Equal(2, outcomes.Count); Assert.Equal(outcomes[0].Result, outcomes[1].Result);
        Assert.Single(svc.Gate.Journal());   // ONE connection to the server wire for two rows
        // A pass of three, cancelled after the first: the others are never touched.
        outcomes.Clear(); using var slow = new PingService(probe, () => null, pause: () => TimeSpan.FromSeconds(30)); slow.Measured += o => { lock (outcomes) outcomes.Add(o); };
        slow.Request(vless); deadline = DateTime.UtcNow.AddSeconds(60); while (DateTime.UtcNow < deadline && outcomes.Count == 0) await Task.Delay(100);
        Assert.Equal(2, slow.Cancel()); Assert.False(slow.Busy); await Task.Delay(1500); Assert.Single(outcomes); Assert.Single(slow.Gate.Journal());
    }
}

public class LanFirewallTests
{
    /// The owner's PC on 2026-12-17 (read from it through the panel; three interface names replaced, the addresses and adapter kinds as they were): the phone's QR code carried 192.168.56.1, the VirtualBox
    /// host-only network, and the phone timed out on it. Only the adapter to the home router has a default gateway.
    [Fact]
    public void The_address_for_the_phones_is_the_adapter_to_the_home_router_not_a_virtual_network_of_the_PC()
    {
        var ownerPc = new[]
        {
            new LanFirewall.LanCandidate("Tailscale", "100.68.221.46", 32, false), new LanFirewall.LanCandidate("WireGuard A", "10.7.0.2", 32, false), new LanFirewall.LanCandidate("WireGuard B", "10.77.0.2", 32, false),
            new LanFirewall.LanCandidate("vEthernet (Lab)", "192.168.100.1", 24, false), new LanFirewall.LanCandidate("vEthernet (External)", "192.168.1.2", 24, true), new LanFirewall.LanCandidate("Ethernet 2", "192.168.56.1", 24, false),
            new LanFirewall.LanCandidate("VMware Network Adapter VMnet1", "192.168.197.1", 24, false), new LanFirewall.LanCandidate("VMware Network Adapter VMnet8", "192.168.184.1", 24, false),
            new LanFirewall.LanCandidate("vEthernet (Default Switch)", "172.29.80.1", 20, false), new LanFirewall.LanCandidate("vEthernet (WSL)", "172.18.192.1", 20, false),
        };
        Assert.Equal(new[] { "192.168.1.2" }, LanFirewall.RankLanAddresses(ownerPc));
        // No adapter with a gateway (a PC on a cable without a router): every private address that is not a point-to-point tunnel, in the order of the adapters.
        Assert.Equal(new[] { "192.168.100.1", "192.168.1.2", "192.168.56.1", "192.168.197.1", "192.168.184.1", "172.29.80.1", "172.18.192.1" }, LanFirewall.RankLanAddresses(ownerPc.Select(c => c with { HasGateway = false })));
    }

    [Fact]
    public void The_rule_is_by_program_for_the_local_subnet_only_and_has_its_own_name()
    {
        var on = LanFirewall.RuleCommands(true, new[] { @"C:\core\sing-box.exe", @"C:\core\xray.exe" }); Assert.Equal(3, on.Count);
        Assert.Equal(new[] { "advfirewall", "firewall", "delete", "rule", $"name={LanFirewall.RuleName}" }, on[0]);
        foreach (var add in on.Skip(1)) { Assert.Contains("remoteip=localsubnet", add); Assert.Contains("dir=in", add); Assert.Contains("protocol=TCP", add); Assert.Contains("action=allow", add); }
        Assert.Single(LanFirewall.RuleCommands(false, new[] { @"C:\core\sing-box.exe" })); Assert.NotEqual("ZapretKVN LAN proxy", LanFirewall.RuleName);   // the Python app's rule is never touched
        var phones = LanFirewall.RuleCommands(true, new[] { @"C:\core\sing-box.exe" }, udp: true); Assert.Equal(3, phones.Count);   // phones use the PC: UDP too, still only the local subnet
        Assert.Contains("protocol=TCP", phones[1]); Assert.Contains("protocol=UDP", phones[2]); Assert.All(phones.Skip(1), add => Assert.Contains("remoteip=localsubnet", add));
        var script = LanFirewall.RemoveBlockingRulesScript(new[] { @"C:\Users\o'neil\core\sing-box.exe" });   // only Block + Inbound + the exact program; a quote in the path is escaped
        Assert.Contains("'C:\\Users\\o''neil\\core\\sing-box.exe'", script); Assert.Contains("$_.Action -eq 'Block'", script); Assert.Contains("$_.Direction -eq 'Inbound'", script); Assert.Contains("-ieq", script);
    }

    [Fact]
    public void Only_a_network_native_global_IPv6_address_counts_as_IPv6_of_the_network()
    {
        Assert.True(UplinkIpv6.IsNativeGlobal("2a03:6f00:14:1::1a0")); Assert.True(UplinkIpv6.IsNativeGlobal("2001:db8::1"));
        Assert.False(UplinkIpv6.IsNativeGlobal("fe80::1%12")); Assert.False(UplinkIpv6.IsNativeGlobal("fd00::1")); Assert.False(UplinkIpv6.IsNativeGlobal("2002:c000:204::1")); Assert.False(UplinkIpv6.IsNativeGlobal("2001:0:4136:e378::1")); Assert.False(UplinkIpv6.IsNativeGlobal("192.168.1.2"));
    }

    /// The rules of the real Windows: once they are right the next start leaves them alone and is done at once (the owner's PC spent 6 to 27 s here at every start, 2026-12-22/23); a block rule Windows made for a core is removed by its name.
    [AdminFact]
    public void Rules_that_are_right_already_are_left_alone_and_a_block_rule_goes_by_its_name()
    {
        var program = Path.Combine(AppContext.BaseDirectory, "Kvn.Tests.exe"); var one = new[] { program }; const string block = "KVN test block";
        void Netsh(params string[] args) { using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh.exe", args) { UseShellExecute = false, CreateNoWindow = true })!; p.WaitForExit(); }
        try
        {
            LanFirewall.Apply(false, one); Assert.False(LanFirewall.Judge(LanFirewall.StoredRules()!, one, true).Open);
            Assert.Equal("", LanFirewall.Apply(true, one, udp: true)); Assert.False(LanFirewall.LastUntouched);
            var state = LanFirewall.Judge(LanFirewall.StoredRules()!, one, true); Assert.True(state.Open, string.Join("\n", LanFirewall.StoredRules()!.Where(r => r.Text.Contains(LanFirewall.RuleName)).Select(r => r.Text))); Assert.Empty(state.Blocks);
            var clock = System.Diagnostics.Stopwatch.StartNew(); Assert.Equal("", LanFirewall.Apply(true, one, udp: true)); Assert.True(LanFirewall.LastUntouched); Assert.InRange(clock.ElapsedMilliseconds, 0, 1000);
            Assert.False(LanFirewall.Judge(LanFirewall.StoredRules()!, one, false).Open);   // a UDP rule too many is not «right»
            Netsh("advfirewall", "firewall", "add", "rule", "name=" + block, "dir=in", "action=block", "program=" + program, "protocol=TCP");
            Assert.Single(LanFirewall.Judge(LanFirewall.StoredRules()!, one, true).Blocks);
            Assert.Equal("", LanFirewall.Apply(true, one, udp: true)); Assert.Equal(1, LanFirewall.LastBlocksRemoved); state = LanFirewall.Judge(LanFirewall.StoredRules()!, one, true); Assert.True(state.Open); Assert.Empty(state.Blocks);
        }
        finally { Netsh("advfirewall", "firewall", "delete", "rule", "name=" + block); LanFirewall.Apply(false, Array.Empty<string>()); }
    }

    /// The devices of the home have a rule of their own, with ports, beside the rule of the LAN proxy: each one is judged by its own name, so neither makes the other be written again at every start.
    [AdminFact]
    public void The_rule_of_the_devices_and_the_rule_of_the_proxy_do_not_disturb_each_other()
    {
        var one = new[] { Path.Combine(AppContext.BaseDirectory, "Kvn.Tests.exe") }; const string devices = "KVN test devices";
        try
        {
            Assert.Equal("", LanFirewall.Apply(true, one, udp: true));
            Assert.Equal("", LanFirewall.Apply(true, one, true, devices, 47814, 47815)); Assert.False(LanFirewall.LastUntouched);
            Assert.Equal("", LanFirewall.Apply(true, one, true, devices, 47814, 47815)); Assert.True(LanFirewall.LastUntouched);
            Assert.Equal("", LanFirewall.Apply(true, one, udp: true)); Assert.True(LanFirewall.LastUntouched);
            Assert.False(LanFirewall.Judge(LanFirewall.StoredRules()!, one, true, devices, 47816, 47815).Open);   // another port is another rule
        }
        finally { LanFirewall.Apply(false, one, ruleName: devices); LanFirewall.Apply(false, Array.Empty<string>()); }
    }

    [AdminFact]
    public void The_real_firewall_gets_the_rule_and_loses_it()
    {
        var program = Path.Combine(AppContext.BaseDirectory, "Kvn.Tests.exe");
        try
        {
            Assert.Equal("", LanFirewall.Apply(true, new[] { program })); Assert.True(LanFirewall.IsOpen());
            Assert.Equal("", LanFirewall.Apply(false, new[] { program })); Assert.False(LanFirewall.IsOpen());
        }
        finally { LanFirewall.Apply(false, Array.Empty<string>()); }
    }
}
