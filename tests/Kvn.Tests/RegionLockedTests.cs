using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Routing;
using Kvn.Runtime;
using Kvn.Services;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// Reports of 2026-12-22: «gemini не хочет работать с квн, конкретно приложение, в браузере нормально всё», and a second person whose own list (`corpus/user-list-gemini-2026-12-22.txt`, as sent) did not help. The template is the shipped
/// one, the changes are the ones a person makes on the routing pages; the live test runs the real cores on a real server.
public class RegionLockedTests
{
    static JsonObject Shipped() => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "default.json")))!;
    static JsonObject RestDirect() { var d = Shipped(); d["route"]!["final"] = "direct"; d["dns"]!["final"] = "bootstrap-dns"; return d; }
    /// The names of the Gemini program from the second report; none of them is in the blocked-sites set.
    public static readonly string[] Program = { "geminiweb-pa.clients6.google.com", "daily-cloudcode-pa.googleapis.com", "proactivebackend-pa.googleapis.com", "alkalimining-pa.googleapis.com", "ai.google.dev" };
    static string Target(JsonObject doc, string host) => RouteExplain.Explain(doc, host, tun: false, (_, _) => false).Target;
    static string? DnsServer(JsonObject doc, string host) => doc["dns"]!["rules"]!.AsArray().OfType<JsonObject>().FirstOrDefault(r => r["domain_suffix"] is JsonArray a && a.Any(s => host == s!.ToString() || host.EndsWith("." + s)))?["server"]?.ToString() ?? doc["dns"]!["final"]!.ToString();

    [Fact]
    public void A_profile_that_sends_the_rest_directly_still_carries_the_Gemini_program_and_its_DNS_through_the_VPN()
    {
        var doc = RestDirect(); foreach (var host in Program) { Assert.Equal("direct", Target(doc, host)); Assert.Equal("bootstrap-dns", DnsServer(doc, host)); }   // the report
        var before = doc.ToJsonString(); var done = RegionLocked.Complete(doc, out var note); Assert.Equal(before, doc.ToJsonString());   // the person's file is not touched
        Assert.NotEmpty(note); foreach (var host in Program.Append("chatgpt.com").Append("claude.ai")) { Assert.Equal("proxy", Target(done, host)); Assert.Equal("proxy-dns", DnsServer(done, host)); }
        foreach (var other in new[] { "www.wikipedia.org", "drive.google.com", "gosuslugi.ru" }) Assert.Equal("direct", Target(done, other));   // nothing else moves
    }

    [Fact]
    public void What_the_person_said_wins()
    {
        var doc = RestDirect(); var rules = doc["route"]!["rules"]!.AsArray(); rules.Add(new JsonObject { ["domain_suffix"] = new JsonArray("google.com"), ["action"] = "route", ["outbound"] = "direct" });
        var done = RegionLocked.Complete(doc, out _); Assert.Equal("direct", Target(done, "geminiweb-pa.clients6.google.com")); Assert.Equal("proxy", Target(done, "daily-cloudcode-pa.googleapis.com")); Assert.Equal("proxy", Target(done, "claude.ai"));
        var direct = SlotConfig.Apply(Shipped(), new Dictionary<string, ServiceMode> { ["gemini"] = ServiceMode.Direct }); Assert.Equal("zapret-app-gemini", Target(RegionLocked.Complete(direct, out _), Program[0]));
    }

    [Fact]
    public void A_person_abroad_who_takes_only_Russia_through_the_VPN_is_left_alone()
    {
        var doc = RestDirect(); foreach (var r in doc["route"]!["rules"]!.AsArray().OfType<JsonObject>().Where(r => r["rule_set"] is JsonArray a && a.Any(t => t!.ToString() == "geoip-ru"))) r["outbound"] = "proxy";
        Assert.Same(doc, RegionLocked.Complete(doc, out var note)); Assert.Empty(note);
    }

    [Fact]
    public void A_service_turned_on_by_an_older_version_gets_the_names_added_since()
    {
        var doc = SlotConfig.Apply(RestDirect(), new Dictionary<string, ServiceMode> { ["gemini"] = ServiceMode.Own }); var old = new[] { "gemini.google.com", "generativelanguage.googleapis.com", "aistudio.google.com", "cloudcode-pa.googleapis.com", "notebooklm.google.com" };   // the list of 0.9.50-1.0.1
        foreach (var rule in doc["route"]!["rules"]!.AsArray().Concat(doc["dns"]!["rules"]!.AsArray()).OfType<JsonObject>().Where(r => (r["outbound"] ?? r["server"])?.ToString() is "zapret-slot-gemini" or "zapret-slot-dns-gemini" && r["domain_suffix"] is not null)) rule["domain_suffix"] = new JsonArray(old.Select(x => (JsonNode?)x).ToArray());
        Assert.Equal("direct", Target(doc, Program[0])); var done = RegionLocked.Complete(doc, out _);
        foreach (var host in Program) { Assert.Equal("zapret-slot-gemini", Target(done, host)); Assert.Equal("zapret-slot-dns-gemini", DnsServer(done, host)); }
    }

    [Fact]
    public void The_list_a_person_brought_from_v2rayN_is_taken_whole_and_geosite_google_is_declared_by_itself()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-geosite-" + Guid.NewGuid().ToString("N")[..8]); var paths = new AppPaths(d, Path.Combine(d, "data")); Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!);
        File.WriteAllText(paths.TemplateFile, RestDirect().ToJsonString()); var list = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "user-list-gemini-2026-12-22.txt")); var cfg = new RoutingConfig(paths);
        Assert.NotEmpty(SimpleRule.Build("proxy", list, "", "", RouteDocument.Tags(Shipped(), "rule_set").ToHashSet()).Errors);   // what the person got
        var parsed = cfg.AddSimple("proxy", list, "", "", false); Assert.Empty(parsed.Errors); var doc = cfg.Load().Document!;
        Assert.Equal("inline", doc["route"]!["rule_set"]!.AsArray().OfType<JsonObject>().Single(s => s["tag"]!.ToString() == "geosite-google")["type"]!.ToString());
        foreach (var host in Program.Append("www.google.com").Append("fonts.googleapis.com")) Assert.Equal("proxy", Target(doc, host));
        cfg.AddSimple("proxy", "geosite:google geosite:openai", "", "", false); Assert.Single(cfg.Load().Document!["route"]!["rule_set"]!.AsArray(), s => s!["tag"]!.ToString() == "geosite-google");
        Assert.Contains("geosite-nosuchlist", Assert.Throws<ArgumentException>(() => cfg.AddSimple("proxy", "geosite:nosuchlist", "", "", false)).Message); Directory.Delete(d, true);
    }

    [RealCoreFact]
    public async Task The_real_core_accepts_every_known_list_and_the_completed_config()
    {
        var doc = RestDirect(); var all = string.Join(' ', KnownGeosites.Names.Select(n => "geosite:" + n)); KnownGeosites.Declare(doc, all); var rule = SimpleRule.Build("proxy", all, "", "", RouteDocument.Tags(doc, "rule_set").ToHashSet()); Assert.Empty(rule.Errors);
        doc["route"]!["rules"]!.AsArray().Insert(2, rule.Rule); doc = RegionLocked.Complete(doc, out _);
        var (level, message) = await ConfigCheck.CheckTextAsync(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"), doc.ToJsonString(), Path.Combine(Path.GetTempPath(), "kvn-region-check")); Assert.True(level == "success", message);
    }
}

[Collection("RealCores")]
public class RegionLockedLiveTests
{
    /// One request to every name through the local proxy, then the core's own list of connections says which way each went.
    static async Task<Dictionary<string, bool>> WaysAsync(int http, int clash, CancellationToken ct)
    {
        var ways = new Dictionary<string, bool>(); using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{http}"), AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) }; using var api = new HttpClient();
        foreach (var host in RegionLockedTests.Program)
        {
            // the list is read WHILE the request runs: a connection the site closes at once is gone from it by the time the answer is here
            var request = client.GetAsync($"https://{host}/", ct);
            for (bool last = false; !ways.ContainsKey(host) && !last;)
            {
                last = request.IsCompleted; var list = JsonNode.Parse(await api.GetStringAsync($"http://127.0.0.1:{clash}/connections", ct))!["connections"] as JsonArray ?? new JsonArray();
                var mine = list.OfType<JsonObject>().LastOrDefault(c => c["metadata"]!["host"]?.ToString() == host); if (mine is not null) ways[host] = mine["chains"]!.AsArray().Any(x => x!.ToString() == "proxy"); else if (!last) await Task.Delay(20, ct);
            }
            try { using var r = await request; } catch (HttpRequestException) { } catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }   // the way is asked, not the answer
        }
        return ways;
    }

    [RealCoreFact]
    public async Task On_a_real_server_a_profile_with_the_rest_direct_sent_the_Gemini_program_past_the_VPN_and_the_app_now_carries_it_through()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-region-" + Guid.NewGuid().ToString("N")[..8]); var paths = new AppPaths(d, Path.Combine(d, "data")) { CoreDirectoryOverride = RealCoreFactAttribute.CoreDir }; Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!);
        var template = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; template["route"]!["final"] = "direct"; File.WriteAllText(paths.TemplateFile, template.ToJsonString());
        var lib = new Library(new StateStore(paths.StateFile), new SubscriptionService()); using (var srv = new RealBodyServer(RealData.Body("vless"))) await lib.AddSubscriptionAsync("vless", srv.Url); using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var server = lib.State.Servers.First(s => s.Scheme == "vless");
        var raw = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", File.ReadAllText(paths.TemplateFile)), PlanNode.From(server.ToImported(), server.Id), new SystemPlanEnvironment(new CoreBundle(RealCoreFactAttribute.CoreDir), Path.Combine(d, "raw")), "default.json");
        Dictionary<string, bool> before, after;
        await using (var session = new ConnectionSession(new CoreBundle(RealCoreFactAttribute.CoreDir), Path.Combine(d, "raw", "runtime"), new BootstrapDns())) { await session.StartAsync(raw, cts.Token); before = await WaysAsync(session.HttpPort, session.ClashApiPort, cts.Token); await session.StopAsync(); }
        await using (var svc = new ConnectionService(paths) { ApplySystemProxy = false }) { await svc.ConnectAsync(server, TunnelMode.Proxy, cts.Token); after = await WaysAsync(svc.HttpPort, svc.ClashApiPort, cts.Token); await svc.DisconnectAsync(); }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "kvn-failover.log"), $"region-locked, through the VPN before: {string.Join(' ', before)} after: {string.Join(' ', after)}{Environment.NewLine}");
        Assert.True(before.Count >= 4 && after.Count >= 4, $"too few connections seen: {before.Count}, {after.Count}"); Assert.All(before, w => Assert.False(w.Value, w.Key)); Assert.All(after, w => Assert.True(w.Value, w.Key));
    }
}
