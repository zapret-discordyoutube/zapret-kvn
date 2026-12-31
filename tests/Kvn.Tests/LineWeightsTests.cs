using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Services;
using Kvn.Services.Reports;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// The weights of the service's lines (`weight` in `zapret-server-ids`, vpnbot 2026-12-25) on the real subscription of the test person, whose reply gets the header the way the service packs it.
[Collection("RealCores")]
public class LineWeightsTests
{
    static string Header(IEnumerable<(string Name, int? Weight)> lines)
    {
        var map = new JsonObject(); int i = 0; foreach (var (name, weight) in lines) { var entry = new JsonObject { ["server_id"] = "srv-" + i++, ["product"] = "vless" }; if (weight is { } w) entry["weight"] = w; map[name] = entry; }
        using var packed = new MemoryStream(); using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes(map.ToJsonString())); return Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    static string Dir() { var d = Path.Combine(Path.GetTempPath(), "kvn-lw-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }
    static string Entry(StoredServer s) => LineFailover.EntryKey(s.Server)!;

    [RealDataFact]
    public async Task The_automatic_choice_takes_a_full_line_last_and_shares_people_by_weight()
    {
        var d = Dir(); var lib = new Library(new StateStore(Path.Combine(d, "state.json")), new SubscriptionService()); using var srv = new RealBodyServer(RealData.Body("vless")); var sub = await lib.AddSubscriptionAsync("vless", srv.Url);
        var all = lib.State.Servers.ToList(); Assert.True(all.Count > 10); int? Weight(StoredServer s) => LineWeights.Of(s, lib.State.Subscriptions); Assert.All(all, s => Assert.Null(Weight(s)));
        var current = all[0]; var usual = ConnectionSupervisor.PickNext(all, current.Id, _ => null, new LineBook())!;
        // the line the old rule takes becomes full: it answers fastest and is still not taken
        async Task Send(Func<StoredServer, int?> weight) { srv.ExtraHeaders = $"zapret-vpn-service: 1\r\nzapret-server-ids: {Header(all.Select(s => (s.ProviderName, weight(s))))}\r\n"; await lib.UpdateSubscriptionAsync(sub.Id, force: true); }
        await Send(s => Entry(s) == Entry(usual) ? 0 : null); Assert.Equal(0, Weight(usual)); Assert.Null(Weight(current)); Assert.Equal(all.Count, lib.State.Subscriptions[0].ServerIds.Count);
        ServerHealth? Fast(string id) => all.First(s => s.Id == id) is var s && Entry(s) == Entry(usual) ? new(15, true, 90) : new(200, true, null);
        var pick = ConnectionSupervisor.PickNext(all, current.Id, Fast, new LineBook(), weight: Weight)!; Assert.NotEqual(Entry(usual), Entry(pick)); Assert.Equal(Entry(usual), Entry(ConnectionSupervisor.PickNext(all, current.Id, Fast, new LineBook())!));
        // nothing else left: the full line is better than none
        var book = new LineBook(); foreach (var s in all.Where(s => Weight(s) != 0 && s.Id != current.Id)) book.NoteFailure(s.Id, DateTime.UtcNow); Assert.Equal(0, Weight(ConnectionSupervisor.PickNext(all, current.Id, Fast, book, weight: Weight)!));
        // weights above zero: a random share, not everybody on the best one
        var other = all.Where(s => Entry(s) != Entry(current)).Take(2).ToList(); await Send(s => s.Id == other[0].Id ? 75 : s.Id == other[1].Id ? 25 : 0);
        var rng = new Random(7); int first = 0; for (int i = 0; i < 2000; i++) { var p = ConnectionSupervisor.PickNext(all, current.Id, _ => null, new LineBook(), weight: Weight, rng: rng)!; Assert.Contains(p, other); if (p.Id == other[0].Id) first++; }
        Assert.InRange(first, 1400, 1600);
        // the smart check and «Авто» of a service follow the same rule
        var nodes = all.Select((s, i) => new SmartNode(s.Id, s.Name, s.Server, null, 100, true, i, Weight: Weight(s))).ToList(); Assert.All(SmartSwitch.SelectCandidates(nodes, current.Id, new SmartSwitchState(), 0, limit: 2), n => Assert.NotEqual(0, n.Weight));
        Assert.Null(SlotAssigner.Assign(new[] { "youtube" }, new[] { new SlotNode("full", "h", Kvn.Domain.ProtocolCore.Xray, true, Full: true) }, null, new Dictionary<string, string>())[0].Node);
        // the service takes the field away (the stand always answers as our service; a foreign one is in Android's LineWeightsTest)
        await Send(_ => null); Assert.All(all, s => Assert.Null(Weight(s)));
    }

    /// The service renames its lines while a VPN runs (2026-12-27): the connection holds the row it began with, the new map knows only the new names.
    [RealDataFact]
    public async Task A_running_connection_keeps_its_server_when_the_lines_are_renamed()
    {
        var d = Dir(); var lib = new Library(new StateStore(Path.Combine(d, "state.json")), new SubscriptionService()); var links = Kvn.Import.SubscriptionPayload.Parse(RealData.Body("vless")).Item1.Where(n => n.Link.Contains('#')).DistinctBy(n => n.Name).Take(40).ToList(); Assert.True(links.Count > 10);
        byte[] Body(Func<int, string> name) => Encoding.UTF8.GetBytes(string.Join("\n", links.Select((n, i) => n.Link[..n.Link.IndexOf('#')] + "#" + Uri.EscapeDataString(name(i)))));
        string Head(Func<int, string> name) => $"zapret-vpn-service: 1\r\nzapret-server-ids: {Header(links.Select((_, i) => (name(i), (int?)(i == 0 ? 0 : 50))))}\r\n";
        string Old(int i) => links[i].Name; string New(int i) => i == 0 ? links[1].Name : "New " + i;   // the first line takes the old name of the second
        using var srv = new RealBodyServer(Body(Old)) { ExtraHeaders = Head(Old) }; var sub = await lib.AddSubscriptionAsync("vless", srv.Url); StoredServer Row(string name) => lib.State.Servers.Single(s => s.ProviderName == name);
        var first = Row(Old(0)); var second = Row(Old(1)); Assert.Equal("srv-0", ReportBridge.ServerRefFor(first, lib.State.Subscriptions)?.ServerId);
        using var renamed = new RealBodyServer(Body(New)) { ExtraHeaders = Head(New) }; lib.Edit(sub.Id, s => { s.Url = renamed.Url; s.Etag = ""; }); await lib.UpdateSubscriptionAsync(sub.Id, force: true);
        Assert.Equal("srv-0", ReportBridge.ServerRefFor(first, lib.State.Subscriptions)?.ServerId); Assert.Equal("srv-1", ReportBridge.ServerRefFor(second, lib.State.Subscriptions)?.ServerId);
        Assert.Equal(0, LineWeights.Of(first, lib.State.Subscriptions)); Assert.Equal(50, LineWeights.Of(second, lib.State.Subscriptions));
        Assert.Equal("srv-0", ReportBridge.ServerRefFor(Row(New(0)), lib.State.Subscriptions)?.ServerId); Assert.Equal("srv-1", ReportBridge.ServerRefFor(Row(New(1)), lib.State.Subscriptions)?.ServerId); Assert.Null(Row(New(0)).WasLine);
        // a second refresh must not take the name of today for the server of then
        await lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Equal("srv-1", ReportBridge.ServerRefFor(second, lib.State.Subscriptions)?.ServerId);
    }

    [Fact]
    public void A_wrong_weight_is_no_weight()
    {
        static string One(string entry) { using var packed = new MemoryStream(); using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes("{\"a\":" + entry + "}")); return Convert.ToBase64String(packed.ToArray()); }
        Assert.Equal(0, ReportContract.ParseLineWeights(One("""{"relay_of":"hipge","product":"vless","via":"0123456789","weight":0}"""))["a"]);
        foreach (var bad in new[] { "\"0\"", "-1", "101", "null", "1.5", "true" }) Assert.Empty(ReportContract.ParseLineWeights(One($$"""{"server_id":"x","product":"vless","weight":{{bad}}}""")));
        Assert.Empty(ReportContract.ParseLineWeights("garbage")); Assert.Empty(ReportContract.ParseLineWeights(null));
    }

    /// The words of 2026-12-31 about the state of a line: a planned restart with its moment, a line that loses connections; every other word and every spoilt moment says nothing.
    [Fact]
    public void The_state_of_a_line_is_read_and_an_unknown_word_says_nothing()
    {
        static LineNote? One(string state) { using var packed = new MemoryStream(); using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes("{\"a\":{\"server_id\":\"x\",\"product\":\"vless\",\"state\":" + state + "}}")); return ReportContract.ParseLineNotes(Convert.ToBase64String(packed.ToArray())).GetValueOrDefault("a"); }
        Assert.Equal((1798750000L, false), (One("""{"word":"reboot","at":1798750000}""")!.RestartAt, One("""{"word":"reboot","at":1798750000}""")!.Drops)); Assert.True(One("""{"word":"drops"}""") is { Drops: true, RestartAt: 0 });
        foreach (var bad in new[] { """{"word":"reboot"}""", """{"word":"reboot","at":"1798750000"}""", """{"word":"reboot","at":-5}""", """{"word":"moving","at":1798750000}""", "\"reboot\"", "null", "7" }) Assert.Null(One(bad));
    }

    [Fact]
    public void A_line_is_left_ten_to_five_minutes_before_its_restart_and_opens_again_half_an_hour_after_it()
    {
        var at = new DateTime(2026, 12, 31, 20, 0, 0, DateTimeKind.Utc); DateTime M(double minutes) => at.AddMinutes(minutes);
        Assert.Equal((false, true, false, true), (PlannedRestart.LeaveNow(at, M(-10.1), 1), PlannedRestart.LeaveNow(at, M(-10), 1), PlannedRestart.LeaveNow(at, M(-5.1), 0), PlannedRestart.LeaveNow(at, M(-5), 0))); Assert.True(PlannedRestart.LeaveNow(at, M(29), 0) && !PlannedRestart.LeaveNow(at, M(30), 1) && !PlannedRestart.LeaveNow(null, at, 1));
        Assert.True(PlannedRestart.NoSpare(at, M(-59)) && !PlannedRestart.NoSpare(at, M(-61)) && !PlannedRestart.NoSpare(at, M(31))); Assert.Equal(M(30), PlannedRestart.ClosedUntil(at, M(1))); Assert.Null(PlannedRestart.ClosedUntil(at, M(30))); Assert.Null(PlannedRestart.ClosedUntil(at, M(-11)));
    }

    /// The whole path on real cores and real servers: the person's pick, the app's own move to a line that the service then calls full, and the app leaving it by itself. A connection that was open before lives on and answers through the server it began on.
    [RealCoreFact]
    public async Task A_full_line_the_app_chose_is_left_and_an_open_connection_lives_on()
    {
        var d = Dir(); var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("vless", srv.Url);
        await using var svc = new ConnectionService(paths) { ApplySystemProxy = false }; var probe = new LatencyProbe(new CoreBundle(paths.CoreDirectory), Path.Combine(d, "speedtest"), svc.Dns); var gate = new ProbeGate(); var check = ConnectionSupervisor.DirectReturnProbe(probe, gate, () => false);
        // three real lines of different entries that work from here
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var works = new List<StoredServer>();
        // «exit-entry · Entry · port»: two entries may lead to one exit, and then the address seen from outside says nothing about the line
        static string ExitOf(StoredServer s) => s.Name.Split('·')[0].Split('-')[0].Trim();
        foreach (var s in lib.State.Servers.Where(s => s.Scheme == "vless").GroupBy(s => (Entry(s), ExitOf(s))).Select(g => g.First())) { if (works.Any(w => Entry(w) == Entry(s) || ExitOf(w) == ExitOf(s))) continue; if ((await check(s, cts.Token)).Ok) works.Add(s); if (works.Count == 3) break; }
        Assert.True(works.Count == 3, "fewer than three real lines answer"); var (pick, full, free) = (works[0], works[1], works[2]); string? fullId = null; svc.PoolProvider = () => works;
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings { CooldownSeconds = 1 }) { NetworkPoll = TimeSpan.FromMinutes(5), ReturnProbe = check, LineWeight = s => s.Id == fullId || s.Id == pick.Id ? 0 : s.Id == free.Id ? 100 : fullId is null ? null : 0 };
        var log = new List<string>(); sup.Log += l => { lock (log) log.Add(DateTime.UtcNow.ToString("HH:mm:ss") + " " + l); }; string Lines() { lock (log) return string.Join(" | ", log); }
        async Task Until(Func<bool> what, int seconds, string why) { var clock = System.Diagnostics.Stopwatch.StartNew(); while (!what()) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds), why + ": " + Lines()); await Task.Delay(200, cts.Token); } }
        await sup.ConnectAsync(pick, TunnelMode.Proxy, ct: cts.Token); Assert.Equal(pick.Id, lib.State.PickedServerId);
        await sup.SwitchSmartAsync(full, "test"); Assert.Equal(full.Id, svc.Current?.Id);
        using var client = new HttpClient(new SocketsHttpHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{svc.HttpPort}"), PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 1, PooledConnectionLifetime = Timeout.InfiniteTimeSpan }) { Timeout = TimeSpan.FromSeconds(20) };
        async Task<string> Exit() => (await client.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace", cts.Token)).Split('\n').First(l => l.StartsWith("ip=")); var before = await Exit();
        fullId = full.Id;
        await Until(() => svc.Current?.Id == free.Id, 150, "the full line was not left"); Assert.Contains("открытые не обрываются", Lines()); Assert.Equal(pick.Id, lib.State.PickedServerId);
        Assert.Equal(before, await Exit());   // the same kept connection, the same exit
        using var fresh = new HttpClient(new SocketsHttpHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{svc.HttpPort}") }) { Timeout = TimeSpan.FromSeconds(20) };
        var after = (await fresh.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace", cts.Token)).Split('\n').First(l => l.StartsWith("ip=")); Assert.True(before != after, $"new connections still leave through {before}: {string.Join(", ", works.Select(ExitOf))} | {Lines()}");
        await sup.DisconnectAsync();
    }
}
