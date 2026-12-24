using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Kvn.Runtime;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// A `strategy` inside a DNS rule holds the core in its old DNS mode (deprecated in sing-box 1.14, gone in 1.16). The services wrote it into every rule of theirs. The answers of the new form are compared with the answers of the
/// old one on the REAL core with the real template and every service turned on.
[Collection("RealCores")]
public class DnsRuleStrategyTests
{
    static readonly string[] Services = SlotCatalog.BuiltIn.Select(s => s.Id).ToArray();
    /// What people have: the template with the services on, as the app wrote it before 1.0.20 (the general word copied into every rule of a service).
    static JsonObject Config(bool appsIpv4Only)
    {
        var config = SlotConfig.Apply((JsonObject)JsonNode.Parse(RealData.Text("template.json"))!, Services); foreach (var r in OfServices(config)) r["strategy"] = config["dns"]!["strategy"]!.DeepClone(); if (!appsIpv4Only) ((JsonObject)config["dns"]!).Remove("strategy"); return config;
    }
    static IEnumerable<JsonObject> OfServices(JsonObject config) => Rules(config).Where(r => r["server"]?.ToString().StartsWith(DnsRuleStrategy.ServicePrefix) == true);
    static List<JsonObject> Rules(JsonObject config) => config["dns"]!["rules"]!.AsArray().OfType<JsonObject>().ToList();

    [RealCoreFact]
    public void The_services_rules_say_nothing_of_their_own_when_the_general_strategy_says_the_same()
    {
        var config = Config(true); int own = Rules(config).Count(r => r.ContainsKey("strategy")); Assert.True(own > 0, "the template with services no longer shows the case");
        var expected = (JsonObject)config.DeepClone(); foreach (var r in Rules(expected)) r.Remove("strategy");
        Assert.Equal(new DnsRuleStrategy.Result(own, 0, 0), DnsRuleStrategy.Apply(config));
        Assert.True(JsonNode.DeepEquals(expected, config), "nothing else changes, no condition is added"); Assert.False(DnsRuleStrategy.Apply(config).Changed);
    }

    const string OwnRule = """{"domain_suffix":["wikipedia.org"],"action":"route","server":"bootstrap-dns","strategy":"ipv4_only"}""";
    static JsonObject Started(JsonObject template, bool appsIpv4Only)
    {
        var run = (JsonObject)template.DeepClone(); var dns = (JsonObject)run["dns"]!; if (!appsIpv4Only) { DnsRuleStrategy.KeepServicesIpv4Only(dns); dns.Remove("strategy"); } DnsRuleStrategy.Apply(run); return run;
    }

    [RealDataFact]
    public void A_saved_template_is_converted_and_the_start_makes_the_same_config_of_it()
    {
        var stock = (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!; Assert.Null(DnsRuleStrategy.Saved(stock));
        var old = Config(true); var saved = DnsRuleStrategy.Saved(old)!; Assert.True(JsonNode.DeepEquals(SlotConfig.Apply(stock, Services), saved), "the same file the services write today");
        foreach (var v4 in new[] { true, false }) Assert.True(JsonNode.DeepEquals(Started(old, v4), Started(saved, v4)), $"IPv4 only: {v4}");
        Assert.Null(DnsRuleStrategy.Saved(saved)); Assert.Equal(Services.Order(), SlotConfig.EnabledSlots(saved).Order()); Assert.Empty(OfServices(SlotConfig.Apply(saved, Array.Empty<string>())));
        // a rule of the person: its own word outlives the general one, so it becomes a pair
        old["dns"]!["rules"]!.AsArray().Insert(0, JsonNode.Parse(OwnRule)); saved = DnsRuleStrategy.Saved(old)!; Assert.DoesNotContain(Rules(saved), r => r.ContainsKey("strategy")); Assert.Equal(Rules(old).Count + 1, Rules(saved).Count);
        // no exact form: not touched at all
        old["dns"]!["rules"]!.AsArray().Add(JsonNode.Parse("""{"rule_set":["geoip-ru"],"action":"route","server":"bootstrap-dns"}""")); Assert.Null(DnsRuleStrategy.Saved(old));
    }

    [RealDataFact]
    public void The_file_is_converted_once_with_a_copy_and_only_our_leftovers_go()
    {
        var root = Directory.CreateTempSubdirectory("kvn-tpl-").FullName; var paths = new Kvn.Services.AppPaths(Path.Combine(root, "app"), Path.Combine(root, "data")); var dir = Path.GetDirectoryName(paths.TemplateFile)!; Directory.CreateDirectory(dir);
        try
        {
            var before = Kvn.Routing.RouteDocument.Dump(Config(true)); File.WriteAllText(paths.TemplateFile, before);
            string ours = Path.Combine(dir, $".default.json.{Guid.NewGuid():N}.tmp"), fresh = Path.Combine(dir, $".default.json.{Guid.NewGuid():N}.tmp"), foreign = Path.Combine(dir, ".mine.json.old.tmp");
            foreach (var f in new[] { ours, fresh, foreign }) File.WriteAllText(f, "{"); foreach (var f in new[] { ours, foreign }) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-3));
            var first = Kvn.Services.SavedTemplate.Renew(paths); Assert.True(first.Converted); Assert.Equal(1, first.Leftovers); Assert.Equal(before, File.ReadAllText(first.Copy));
            Assert.True(!File.Exists(ours) && File.Exists(fresh) && File.Exists(foreign)); Assert.DoesNotContain(OfServices((JsonObject)JsonNode.Parse(File.ReadAllText(paths.TemplateFile))!), r => r.ContainsKey("strategy"));
            File.WriteAllText(paths.TemplateFile, before); Assert.False(Kvn.Services.SavedTemplate.Renew(paths).Converted); Assert.Equal(before, File.ReadAllText(paths.TemplateFile));   // what the person writes later is theirs
        }
        finally { Directory.Delete(root, true); }
    }

    [RealCoreFact]
    public async Task The_real_core_answers_the_same_from_the_converted_template()
    {
        var old = Config(true); old["dns"]!["rules"]!.AsArray().Insert(0, JsonNode.Parse(OwnRule)); var saved = DnsRuleStrategy.Saved(old)!; ((JsonObject)old["dns"]!).Remove("strategy");   // the programs may use IPv6: the case where the words differ
        var (before, _) = await AskAsync(old); var (after, log) = await AskAsync(Started(saved, false));
        Assert.Equal(before, after); Assert.Equal((true, false), after["www.wikipedia.org"]); Assert.DoesNotContain("deprecated", log); Assert.DoesNotContain("FATAL", log);
    }

    [RealCoreFact]
    public void A_config_that_needs_the_old_mode_is_left_as_it_was_because_a_mixture_stops_the_core()
    {
        foreach (var rule in new[] { """{"rule_set":["geoip-ru"],"action":"route","server":"bootstrap-dns"}""", """{"ip_cidr":["10.0.0.0/8"],"action":"route","server":"bootstrap-dns"}""" })
        {
            var config = Config(false); config["dns"]!["rules"]!.AsArray().Add(JsonNode.Parse(rule)); var before = config.DeepClone(); var result = DnsRuleStrategy.Apply(config);
            Assert.True(result is { Changed: false, Left: > 0 }); Assert.True(JsonNode.DeepEquals(before, config));
        }
    }

    [RealCoreFact]
    public async Task The_real_core_gives_the_same_answers_and_no_longer_warns()
    {
        foreach (var appsIpv4Only in new[] { true, false })
        {
            var old = Config(appsIpv4Only); var now = (JsonObject)old.DeepClone(); var result = DnsRuleStrategy.Apply(now); Assert.True(result.Left == 0 && (appsIpv4Only ? result.Dropped : result.Paired) > 0);
            var (before, logBefore) = await AskAsync(old); var (after, logAfter) = await AskAsync(now);
            Assert.Contains("deprecated", logBefore); Assert.DoesNotContain("deprecated", logAfter); Assert.DoesNotContain("FATAL", logAfter);
            Assert.Equal(before, after);
            Assert.Equal((true, false), after["www.youtube.com"]);                 // the service: IPv4 only in both cases
            Assert.Equal((true, !appsIpv4Only), after["www.wikipedia.org"]);       // everything else follows the switch
        }
    }

    /// The DNS part of the plan word for word in the real core, the servers dialled directly; for each name: is there an A answer, is there an AAAA answer.
    static async Task<(Dictionary<string, (bool V4, bool V6)> Answers, string Log)> AskAsync(JsonObject source)
    {
        var config = (JsonObject)source.DeepClone(); int port; using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        config.Remove("experimental"); config["log"] = new JsonObject { ["level"] = "info" };
        config["inbounds"] = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "ask", ["listen"] = "127.0.0.1", ["listen_port"] = port });
        var outbounds = config["outbounds"]!.AsArray(); foreach (var o in outbounds.OfType<JsonObject>().Where(o => o["tag"]?.ToString() == "proxy").ToList()) outbounds.Remove(o);
        outbounds.Add(new JsonObject { ["type"] = "selector", ["tag"] = "proxy", ["outbounds"] = new JsonArray("direct") });
        config["route"]!["rules"] = new JsonArray(new JsonObject { ["inbound"] = new JsonArray("ask"), ["action"] = "hijack-dns" });
        if (!OperatingSystem.IsWindows()) ((JsonObject)config["route"]!).Remove("auto_detect_interface");   // the network of the Linux container is a tunnel itself: a socket bound to its adapter leaves it
        var file = Path.Combine(Path.GetTempPath(), "kvn-dnsrules-" + Guid.NewGuid().ToString("N")[..8] + ".json"); await File.WriteAllTextAsync(file, config.ToJsonString());
        using var core = Process.Start(new ProcessStartInfo(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"), $"run -c \"{file}\" -D \"{RealCoreFactAttribute.CoreDir}\"") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        var log = new System.Text.StringBuilder(); core.ErrorDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); }; core.OutputDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); }; core.BeginErrorReadLine(); core.BeginOutputReadLine();
        string Log() { lock (log) return log.ToString(); }
        try
        {
            for (int i = 0; i < 100 && !Log().Contains("sing-box started") && !core.HasExited; i++) await Task.Delay(100);
            Assert.False(core.HasExited, "the core did not start: " + Log());
            var answers = new Dictionary<string, (bool, bool)>();
            foreach (var name in new[] { "www.youtube.com", "chatgpt.com", "www.wikipedia.org", "ya.ru" }) answers[name] = (await HasAsync(port, name, 1), await HasAsync(port, name, 28));
            return (answers, Log());
        }
        finally { try { core.Kill(true); await core.WaitForExitAsync(); } catch (InvalidOperationException) { } File.Delete(file); }
    }

    /// One real query; an unanswered one is asked again (a live resolver), a third silence is a failure and never «no address».
    static async Task<bool> HasAsync(int port, string name, byte type)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var id = (ushort)Random.Shared.Next(1, 65535); var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in name.Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
            q.AddRange(new byte[] { 0, 0, type, 0, 1 });
            using var udp = new UdpClient(AddressFamily.InterNetwork); await udp.SendAsync(q.ToArray(), q.Count, new IPEndPoint(IPAddress.Loopback, port)); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                var r = (await udp.ReceiveAsync(limit.Token)).Buffer; if ((r[3] & 15) != 0) continue;   // SERVFAIL: the resolver, not the rule
                int at = q.Count, count = r[6] << 8 | r[7];
                for (int i = 0; i < count; i++)
                {
                    while (r[at] != 0 && r[at] < 0xC0) at += r[at] + 1; at += r[at] == 0 ? 1 : 2; int kind = r[at] << 8 | r[at + 1], size = r[at + 8] << 8 | r[at + 9]; at += 10 + size;
                    if (kind == type) return true;
                }
                return false;
            }
            catch (OperationCanceledException) { }
        }
        throw new TimeoutException($"no answer for {name} type {type}");
    }
}
