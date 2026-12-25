using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Needs only the real Xray core, on any system.
public sealed class XrayFactAttribute : FactAttribute
{
    public static string Exe => Environment.GetEnvironmentVariable("KVN_XRAY_EXE") is { Length: > 0 } e ? e : new CoreBundle(RealCoreFactAttribute.CoreDir).Xray;
    public XrayFactAttribute() { if (!File.Exists(Exe)) Skip = "no real Xray here (set KVN_XRAY_EXE or KVN_CORE_DIR)"; }
}

/// The Xray pool on REAL cores: real xray.exe servers on loopback (the same real core, started as servers), the real planner on the real template, the real sing-box front. No Xray server of the test subscription
/// is used to be killed and restarted: loopback servers are the honest stand-in for servers we may stop at will.
[Collection("RealCores")]
public class XrayPoolTests
{
    internal static Process StartServer(CoreBundle bundle, string work, int port, string uuid, string? accessLog = null)
    {
        var cfg = Path.Combine(work, $"xray-server{port}.json");
        File.WriteAllText(cfg, new JsonObject
        {
            ["log"] = accessLog is null ? new JsonObject { ["loglevel"] = "error" } : new JsonObject { ["loglevel"] = "info", ["access"] = accessLog },
            ["inbounds"] = new JsonArray(new JsonObject { ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "vless", ["settings"] = new JsonObject { ["clients"] = new JsonArray(new JsonObject { ["id"] = uuid }), ["decryption"] = "none" }, ["streamSettings"] = new JsonObject { ["network"] = "tcp" } }),
            ["outbounds"] = new JsonArray(new JsonObject { ["protocol"] = "freedom" }),
        }.ToJsonString());
        var psi = new ProcessStartInfo(bundle.Xray) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bundle.Directory };
        foreach (var a in new[] { "run", "-c", cfg }) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    static PlanNode Node(string uuid, int port, string name, string query = "type=tcp&security=none&encryption=none") => PlanNode.From(LinkParser.ParseSingle($"vless://{uuid}@127.0.0.1:{port}?{query}#{name}"), name);

    /// Cores that appeared after the snapshot and stay. `xray api bo` is a short-lived process of its own (the control call) and may still be on its way out (antivirus scans every start), so the list is read again for up to 5 s.
    internal static async Task<List<string>> CoresStartedSince(HashSet<int> before)
    {
        List<string> Now() => Process.GetProcessesByName("xray").Concat(Process.GetProcessesByName("sing-box")).Where(p => !before.Contains(p.Id)).Select(p => { try { return $"{p.ProcessName} pid={p.Id} age={(DateTime.Now - p.StartTime).TotalSeconds:0.0}s"; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; } }).Where(x => x.Length > 0).ToList();
        var found = Now(); for (int i = 0; i < 20 && found.Count > 0; i++) { await Task.Delay(250); found = Now(); }
        return found;
    }

    internal static async Task<bool> Fetch(HttpClient http, string tag, int seconds = 6)
    {
        try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)); using var request = new HttpRequestMessage(HttpMethod.Get, $"http://example.com/?{tag}"); request.Headers.ConnectionClose = true; using var reply = await http.SendAsync(request, cts.Token); return (await reply.Content.ReadAsStringAsync(cts.Token)).Contains("Example Domain"); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    [RealCoreFact]
    public async Task Real_Xray_pool_is_pinned_to_the_selected_server_and_switches_hot_without_restarting_any_core()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-xpool-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var uuid0 = Guid.NewGuid().ToString(); var uuid1 = Guid.NewGuid().ToString(); int[] ports = { 18391, 18392 };
        var servers = new Process?[] { StartServer(bundle, work, ports[0], uuid0), StartServer(bundle, work, ports[1], uuid1) };
        try
        {
            await Task.Delay(1500);
            var pool = new List<PlanNode> { Node(uuid0, ports[0], "pool-0"), Node(uuid1, ports[1], "pool-1") };
            var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
            var plan = RuntimePlanner.PlanProxy(doc, pool[0], new SystemPlanEnvironment(bundle, work), "default.json", pool);
            Assert.Equal("hybrid_xray_sidecar", plan["outcome"]!.ToString()); Assert.Equal(2, plan["selector_tags"]!.AsObject().Count);
            var tag0 = plan["selector_tags"]!["pool-0"]!.ToString(); var tag1 = plan["selector_tags"]!["pool-1"]!.ToString(); Assert.Equal(tag0, plan["selected_outbound_tag"]!.ToString());
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await session.StartAsync(plan, cts.Token);
            Assert.Empty(session.PrunedOutboundTags); Assert.False(session.SingleNodeXray);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.True(await Fetch(http, "first", 25), "a page through the pinned first server");

            // 1. The balancer is random until it is pinned: with the second server dead, six fresh connections ALL succeed only if the pin on the first one holds.
            servers[1]!.Kill(true); await Task.Delay(500);
            for (int i = 0; i < 6; i++) Assert.True(await Fetch(http, "pin" + i), $"connection {i} through the pinned server");

            // 2. Swap which server is alive: the first dies, the second returns. Nothing was told to switch, so the pinned (dead) server still carries the traffic and fails: the pin is real.
            servers[0]!.Kill(true); servers[1] = StartServer(bundle, work, ports[1], uuid1); await Task.Delay(1500);
            Assert.False(await Fetch(http, "dead", 4), "the pin must keep the traffic on the dead first server until a switch is made");
            var processes = Process.GetProcessesByName("xray").Concat(Process.GetProcessesByName("sing-box")).Select(p => p.Id).ToHashSet();

            // 3. The hot switch: the balancer is pinned to the second server and sing-box moves to the other relay.
            Assert.True(await session.SwitchXrayPoolAsync(plan, tag1, tag0, cts.Token), "the hot switch must be accepted");
            Assert.NotEqual("__app_hybrid_relay_a", plan["hybrid_relay_selected_tag"]!.ToString());
            for (int i = 0; i < 4; i++) Assert.True(await Fetch(http, "switched" + i, 15), $"connection {i} after the switch");
            var newcomers = await CoresStartedSince(processes); Assert.True(newcomers.Count == 0, "a core was started by the switch: " + string.Join("; ", newcomers));
            Assert.Equal(tag1, plan["selected_outbound_tag"]!.ToString());
        }
        finally { foreach (var s in servers) { try { if (s is { HasExited: false }) s.Kill(true); } catch (InvalidOperationException) { } } try { Directory.Delete(work, true); } catch (IOException) { } }
    }


    /// Rows of public lists as they came to the intake on 2026-12-25 (the name glued to the transport, a transport Xray dropped, a REALITY key that is not a key): five of them the core refuses one by one. The list must never keep
    /// the selected server from connecting (before: the seventh refused row ended every start, and nothing was remembered for the next one).
    static List<PlanNode> ListWithBrokenRows(string goodUuid, int goodPort)
    {
        string glued = Uri.EscapeDataString("tcp#🇫🇮84@channel"); var id = Guid.NewGuid().ToString(); var pool = new List<PlanNode> { Node(goodUuid, goodPort, "good"), Node(id, 18401, "glued", $"security=none&encryption=none&type={glued}"), Node(id, 18402, "none", "type=none&security=none&encryption=none"), Node(id, 18403, "http2", "type=http&security=none&encryption=none") };
        for (int i = 0; i < 5; i++) pool.Add(Node(id, 18410 + i, "key-" + i, "type=tcp&security=reality&pbk=not-a-key&sid=zz&sni=example.com&fp=chrome&encryption=none"));
        return pool;
    }

    [RealCoreFact]
    public async Task Broken_rows_of_a_list_never_keep_the_selected_server_from_connecting()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-xlist-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var uuid = Guid.NewGuid().ToString(); var server = StartServer(bundle, work, 18400, uuid);
        try
        {
            await Task.Delay(1500); var pool = ListWithBrokenRows(uuid, 18400);
            var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), pool[0], new SystemPlanEnvironment(bundle, work), "default.json", pool);
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await session.StartAsync(plan, cts.Token);
            Assert.True(session.SingleNodeXray); Assert.Equal(XrayControl.MaxPoolPruneRetries + 1, session.PrunedOutboundTags.Count);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.True(await Fetch(http, "alone", 25), "the selected server carries the page though the rest of the list is broken");
        }
        finally { try { if (!server.HasExited) server.Kill(true); } catch (InvalidOperationException) { } try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    /// Neither too much nor too little is left out of the pool by the name of its transport: the real core is asked about every Xray server of the link corpus.
    [XrayFact]
    public void The_planner_refuses_exactly_the_transports_the_real_core_refuses()
    {
        var records = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!["records"]!.AsArray(); int removed = 0, taken = 0;
        foreach (var link in records.Where(r => r!["error"] is null).Select(r => r!["link"]!.ToString()).Distinct())
        {
            var node = PlanNode.From(LinkParser.ParseSingle(link), "x"); if (node.Core != Kvn.Domain.ProtocolCore.Xray) continue;
            var path = Path.Combine(Path.GetTempPath(), "kvn-xname-" + Guid.NewGuid().ToString("N")[..8] + ".json"); var outbound = XrayOutbound.ForCore(node.Outbound);
            try
            {
                File.WriteAllText(path, new JsonObject { ["outbounds"] = new JsonArray(outbound) }.ToJsonString()); var psi = new ProcessStartInfo(XrayFactAttribute.Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var a in new[] { "run", "-test", "-c", path }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!; var errors = p.StandardError.ReadToEndAsync(); var text = p.StandardOutput.ReadToEnd() + errors.GetAwaiter().GetResult(); p.WaitForExit(); bool byName = System.Text.RegularExpressions.Regex.IsMatch(text, "feature \\w+ transport .*has been removed|unknown transport protocol");   // other removed settings (allowInsecure) are not a name
                Assert.True((Kvn.Domain.XraySettings.UnknownTransport(node.Outbound) is not null) == byName, $"{node.Scheme} over {outbound["streamSettings"]?["network"]}: the core says otherwise"); if (byName) removed++; else taken++;
            }
            finally { File.Delete(path); }
        }
        Assert.True(removed >= 2 && taken >= 8, $"removed {removed}, taken {taken}");
    }

    /// The same list against the real core alone, without the session (it needs Windows): `KVN_XRAY_EXE` names the core, so this runs on Linux too.
    [XrayFact]
    public async Task The_real_core_starts_with_the_selected_server_after_it_refused_the_rows_of_a_list()
    {
        var exe = XrayFactAttribute.Exe;
        var work = Path.Combine(Path.GetTempPath(), "kvn-xrows-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        try
        {
            var nodes = ListWithBrokenRows(Guid.NewGuid().ToString(), 18400); var pool = XrayOutboundPool.Build(nodes);
            Assert.Equal(new[] { "http2" }, pool.Excluded.Keys); Assert.Contains("http", pool.Excluded["http2"]);   // left out before the start: the core would refuse it by name
            JsonObject Config(IEnumerable<JsonObject> outbounds) => new() { ["inbounds"] = new JsonArray(new JsonObject { ["listen"] = "127.0.0.1", ["port"] = 18420, ["protocol"] = "socks" }), ["outbounds"] = new JsonArray(outbounds.Select(o => (JsonNode?)o.DeepClone()).ToArray()) };
            async Task<(int Code, List<string> Lines)> Test(JsonObject config)
            {
                var path = Path.Combine(work, "xray.json"); File.WriteAllText(path, config.ToJsonString()); var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var a in new[] { "run", "-test", "-c", path }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!; var o = p.StandardOutput.ReadToEndAsync(); var er = p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); return (p.ExitCode, (await o + "\n" + await er).Split('\n').ToList());
            }
            // the rows as they were stored: this is what the core said on that PC
            var raw = nodes[0].Outbound.DeepClone().AsObject(); raw["tag"] = XrayControl.OutboundPrefix + "raw"; raw["streamSettings"]!["network"] = "tcp#🇫🇮84@channel"; var refused = await Test(Config([raw]));
            Assert.NotEqual(0, refused.Code); Assert.Contains("unknown transport protocol", XrayControl.RefusalReason(refused.Lines)); Assert.Equal(0, (await Test(Config([XrayOutbound.ForCore(raw)]))).Code);
            var config = Config(pool.Outbounds()); var selected = pool.Tags["good"]; int starts = 0, named = 0; bool alone = false;
            while (true)
            {
                var (code, lines) = await Test(config); starts++; if (code == 0) break;
                var tag = XrayControl.FailedOutboundTag(lines); if (tag.Length > 0) named++; var next = XrayControl.AfterRefusal(config, tag, selected, starts - 1); Assert.NotNull(next); (config, alone) = next.Value; Assert.True(starts < 10);
            }
            Assert.True(alone); Assert.Equal(1, XrayControl.PoolSize(config)); Assert.Equal((XrayControl.MaxPoolPruneRetries + 2, XrayControl.MaxPoolPruneRetries + 1), (starts, named)); Assert.Equal(selected, config["outbounds"]![0]!["tag"]!.ToString());
            Assert.Null(XrayControl.AfterRefusal(config, selected, selected, 0));   // the selected server itself is refused: the person is told, nothing starts without it
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }

    /// A server the real core refuses to build ends the start of a pool of a hundred: the core names its tag, the app takes that server out and starts again (up to three times); the others work.
    [RealCoreFact]
    public async Task Real_Xray_core_refusing_one_pool_server_is_pruned_and_the_rest_start()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-xprune-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(work);
        var uuid0 = Guid.NewGuid().ToString(); var uuid1 = Guid.NewGuid().ToString(); var server = StartServer(bundle, work, 18393, uuid0);
        try
        {
            await Task.Delay(1500);
            // A REALITY server whose public key is not a key: the real core stops parsing at it ("failed to build stream settings").
            var bad = Node(uuid1, 18394, "pool-bad", "type=tcp&security=reality&pbk=not-a-key&sid=zz&sni=example.com&fp=chrome&encryption=none");
            var pool = new List<PlanNode> { bad, Node(uuid0, 18393, "pool-good") }; var doc = SingboxContracts.Parse("default.json", RealData.Text("template.json"));
            var plan = RuntimePlanner.PlanProxy(doc, pool[1], new SystemPlanEnvironment(bundle, work), "default.json", pool);
            Assert.Equal(2, plan["selector_tags"]!.AsObject().Count);   // the planner cannot know: only the core refuses it
            await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime")); using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await session.StartAsync(plan, cts.Token);
            Assert.Equal(new[] { plan["selector_tags"]!["pool-bad"]!.ToString() }, session.PrunedOutboundTags);
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{session.HttpPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(25) };
            Assert.True(await Fetch(http, "after-prune", 25), "the good server carries the page after the refused one was taken out");
        }
        finally { try { if (!server.HasExited) server.Kill(true); } catch (InvalidOperationException) { } try { Directory.Delete(work, true); } catch (IOException) { } }
    }
}
