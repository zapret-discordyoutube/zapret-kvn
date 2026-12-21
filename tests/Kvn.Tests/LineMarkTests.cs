using System.Net;
using System.Net.Sockets;
using System.Text;
using Kvn.Cores;
using Kvn.Outage;
using Kvn.Runtime;
using Kvn.Services;
using Kvn.Services.Servers;
using Xunit;
namespace Kvn.Tests;

/// The red mark of a line that does not connect from this PC, on the real subscription (the rules alone are in `OutageCasesTests`).
[Collection("RealCores")]
public class LineMarkTests
{
    static string Dir() { var d = Path.Combine(Path.GetTempPath(), "kvn-marks-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); return d; }

    /// The service moves the lines that do not work to the end of the subscription (vpnbot, 2026-12-22): the mark must stay on its line. And no automatic choice takes a marked line.
    [RealDataFact]
    public async Task The_mark_stays_on_its_line_when_the_subscription_changes_the_order_and_the_automatic_choice_skips_it()
    {
        var d = Dir(); var lib = new Library(new StateStore(Path.Combine(d, "state.json")), new SubscriptionService()); var body = RealData.Body("vless"); using var srv = new RealBodyServer(body); var sub = await lib.AddSubscriptionAsync("vless", srv.Url);
        var network = "home"; var store = new LineMarkStore(Path.Combine(d, "line-marks.json"), () => network, listen: false); var before = lib.State.Servers.ToList(); Assert.True(before.Count > 10);
        Assert.Equal(before.Count, before.Select(LineMarkStore.Key).Distinct().Count());
        var bad = before[1]; await store.Note(before[0], LineSign.Worked); await store.Note(bad, LineSign.ConnectFailed); Assert.Equal(new[] { bad.Id }, store.Marked(before).Keys);
        Assert.Equal(bad.Id, ConnectionSupervisor.PickNext(before, before[0].Id, _ => null)!.Id);   // without the mark the next in the list is this very line
        for (int i = 0; i < before.Count; i++) Assert.NotEqual(bad.Id, ConnectionSupervisor.PickNext(before, before[i].Id, _ => null, new LineBook(), marked: store.Marked(before).Keys.ToHashSet())?.Id);

        var text = Encoding.UTF8.GetString(body).Trim(); bool packed = !text.Contains("://"); if (packed) text = Encoding.UTF8.GetString(Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '=')));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse(); var turned = string.Join('\n', lines); srv.Body = Encoding.UTF8.GetBytes(packed ? Convert.ToBase64String(Encoding.UTF8.GetBytes(turned)) : turned); await lib.UpdateSubscriptionAsync(sub.Id, force: true);
        var after = lib.State.Servers.ToList(); Assert.Equal(before.Count, after.Count); Assert.NotEqual(before[0].Link, after[0].Link);
        var again = new LineMarkStore(Path.Combine(d, "line-marks.json"), () => network, listen: false); var kept = Assert.Single(again.Marked(after)); Assert.Equal(bad.Link, after.First(s => s.Id == kept.Key).Link);
        Assert.DoesNotContain(bad.Server, File.ReadAllText(Path.Combine(d, "line-marks.json")));   // hashes only
        network = "phone"; bool forgot = false; again.Changed += f => forgot |= f; await again.InternetWorks(); Assert.Empty(again.Marked(after)); Assert.True(forgot);
    }

    /// A real server whose way is cut: the connect "succeeds" (Xray dials with the first request) and carries nothing, the line is marked and the automatic choice skips it; another real line gets no mark; the first answer after the way is back takes the mark off.
    [RealCoreFact]
    public async Task A_real_line_that_fails_to_connect_is_marked_and_its_first_success_takes_the_mark_off()
    {
        var d = Dir(); var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); File.WriteAllText(paths.TemplateFile, RealData.Text("template.json"));
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("vless", srv.Url); var good = lib.State.Servers.First(s => s.Scheme == "vless");
        var real = (await new BootstrapDns().ResolveAsync(good.Server)).Addresses.First(a => !a.Contains(':')); var here = Dns.GetHostAddresses(Dns.GetHostName()).First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        using var way = new SilentServerTests.CuttableWay(here, real, good.Port); var line = lib.AddLink(System.Text.RegularExpressions.Regex.Replace(good.Link, @"@[^:/?#]+:", $"@{here}:"));
        var store = new LineMarkStore(Path.Combine(d, "line-marks.json"), () => "home", listen: false); await using var svc = new ConnectionService(paths) { ApplySystemProxy = false, Dns = new BootstrapDns(null, (_, _, _, _) => Task.FromResult(new HashSet<string> { here.ToString() })) };
        using var sup = new ConnectionSupervisor(svc, lib, () => new SupervisorSettings { AutoSwitch = false }) { NetworkPoll = TimeSpan.FromMinutes(5) }; store.Follow(svc, sup); int answered = 0; sup.LineAnswered += _ => Interlocked.Increment(ref answered);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6)); async Task Until(Func<bool> what, string why) { var clock = System.Diagnostics.Stopwatch.StartNew(); while (!what()) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(100), why); await Task.Delay(200, cts.Token); } }
        way.Cut(); await sup.ConnectAsync(line, TunnelMode.Proxy, ct: cts.Token); Assert.Null(store.Since(line)); await Until(() => store.Since(line) is not null, "the dead line got no mark"); Assert.Equal(0, answered); Assert.Null(store.Since(good));
        Assert.DoesNotContain(line.Id, lib.State.Servers.Select(s => ConnectionSupervisor.PickNext(lib.State.Servers, s.Id, _ => null, marked: sup.MarkedLines!(lib.State.Servers))?.Id)); await sup.DisconnectAsync();
        way.Restore(); await sup.ConnectAsync(line, TunnelMode.Proxy, ct: cts.Token); await Until(() => store.Since(line) is null, "the line answers and keeps its mark"); Assert.Equal(1, answered); await sup.DisconnectAsync();
    }
}
