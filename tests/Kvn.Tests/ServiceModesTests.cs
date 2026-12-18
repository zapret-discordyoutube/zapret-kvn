using System.Text.Json.Nodes;
using Kvn.Services;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// The page «Сервисы» as ready-made settings (owner 2026-12-18: «готовые шаблоны приложений и разные сервера для разных ИИ»): every service through the main server, a server of its own or past the tunnel,
/// written into the REAL sing-box template by the app's own writer; the single AI service of older versions becomes four; the proxy variables come back exactly like the Windows proxy.
public class ServiceModesTests
{
    static JsonObject Template() => (JsonObject)JsonNode.Parse(RealData.Text("template.json"))!;
    static IEnumerable<string> Tags(JsonObject c) => c["outbounds"]!.AsArray().OfType<JsonObject>().Select(o => o["tag"]!.ToString());
    static IEnumerable<string?> RuleTargets(JsonObject c) => c["route"]!["rules"]!.AsArray().OfType<JsonObject>().Select(r => r["outbound"]?.ToString());

    [RealDataFact]
    public void Every_mode_is_written_read_back_switched_in_place_and_removed_without_a_trace()
    {
        var template = Template();
        var modes = new Dictionary<string, ServiceMode> { ["openai"] = ServiceMode.Own, ["gemini"] = ServiceMode.Main, ["discord"] = ServiceMode.Main, ["steam"] = ServiceMode.Direct, ["youtube"] = ServiceMode.Own };
        var written = SlotConfig.Apply(template, modes);
        Assert.Equal(modes.OrderBy(kv => kv.Key), SlotConfig.Modes(written).OrderBy(kv => kv.Key));
        Assert.Contains("zapret-slot-openai", Tags(written)); Assert.Contains("zapret-app-discord", Tags(written)); Assert.Contains("zapret-app-steam", Tags(written));
        var steam = written["outbounds"]!.AsArray().OfType<JsonObject>().Single(o => o["tag"]!.ToString() == "zapret-app-steam");
        Assert.Equal("direct", steam["outbounds"]![0]!.ToString());
        // the app rules stand before the first rule to the main server, so a blocked-sites rule set cannot take them
        var targets = RuleTargets(written).ToList(); int firstProxy = targets.IndexOf("proxy");
        Assert.True(targets.IndexOf("zapret-app-steam") < firstProxy && targets.IndexOf("zapret-app-discord") < firstProxy && targets.IndexOf("zapret-slot-openai") < firstProxy);
        Assert.True(JsonNode.DeepEquals(written, SlotConfig.Apply(written, modes)), "writing the same choice twice changes nothing");

        // Discord moves from the main server to past the tunnel: only its selector's member changes, its rules keep their place
        var rulesBefore = written["route"]!["rules"]!.ToJsonString();
        modes["discord"] = ServiceMode.Direct; var moved = SlotConfig.Apply(written, modes);
        Assert.Equal(ServiceMode.Direct, SlotConfig.Modes(moved)["discord"]); Assert.Equal(rulesBefore, moved["route"]!["rules"]!.ToJsonString());

        // Gemini from the main server to a server of its own: the app selector goes, the slot comes
        modes["gemini"] = ServiceMode.Own; var own = SlotConfig.Apply(moved, modes);
        Assert.DoesNotContain("zapret-app-gemini", Tags(own)); Assert.Contains("zapret-slot-gemini", Tags(own)); Assert.DoesNotContain("zapret-app-gemini", RuleTargets(own));

        var off = SlotConfig.Apply(own, new Dictionary<string, ServiceMode>());
        Assert.True(JsonNode.DeepEquals(template, off), "everything off gives the template back exactly");
    }

    [RealDataFact]
    public void The_single_AI_service_of_older_versions_becomes_four_and_leaves_nothing_behind()
    {
        var old = SlotConfig.Apply(Template(), new[] { "ai", "telegram" }, SlotCatalog.Legacy);   // what 0.9.49 and older wrote
        Assert.True(SlotConfig.HasLegacyAi(old));
        var moved = SlotConfig.MigrateLegacy(old);
        Assert.False(SlotConfig.HasLegacyAi(moved));
        var modes = SlotConfig.Modes(moved);
        foreach (var id in SlotCatalog.AiSplit) Assert.Equal(ServiceMode.Own, modes[id]);
        Assert.Equal(ServiceMode.Own, modes["telegram"]); Assert.Equal(SlotCatalog.AiSplit.Length + 1, modes.Count);
        var text = moved.ToJsonString();
        Assert.DoesNotContain("zapret-slot-ai\"", text); Assert.DoesNotContain("zapret-slot-dns-ai", text);   // selector, rules, DNS servers and DNS rules of the old service
        Assert.True(JsonNode.DeepEquals(moved, SlotConfig.MigrateLegacy(moved)), "a moved config is left alone");
        // the names of the old service are all still covered by the four
        var covered = SlotCatalog.AiSplit.SelectMany(id => SlotCatalog.ById(id)!.DomainSuffixes).ToHashSet();
        Assert.All(SlotCatalog.AiDomains, d => Assert.Contains(d, covered));
        Assert.All(SlotCatalog.AiProcesses, p => Assert.Contains(p, SlotCatalog.AiSplit.SelectMany(id => SlotCatalog.ById(id)!.ProcessNames)));
    }

    [Fact]
    public void The_proxy_variables_of_the_user_come_back_on_the_real_registry_unless_the_user_changed_them()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "kvn-envproxy-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        var before = EnvProxy.Read();
        try
        {
            var env = new EnvProxy(Path.Combine(dir, "env-proxy-backup.json"));
            env.Enable("127.0.0.1", 2080);
            var on = EnvProxy.Read(); Assert.Equal("http://127.0.0.1:2080", on["HTTPS_PROXY"]); Assert.Equal("http://127.0.0.1:2080", on["ALL_PROXY"]); Assert.Contains("localhost", on["NO_PROXY"]);
            env.Enable("127.0.0.1", 2082);   // a second connect on another port while we own the variables
            Assert.Equal(ProxyReleaseOutcome.Restored, env.Restore());
            Assert.Equal(before.OrderBy(kv => kv.Key), EnvProxy.Read().OrderBy(kv => kv.Key));
            Assert.Equal(ProxyReleaseOutcome.NothingToDo, env.Restore());

            env.Enable("127.0.0.1", 2080);
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Environment", true)) k.SetValue("HTTPS_PROXY", "http://corp-proxy:3128");   // the user set their own while we were on
            Assert.Equal(ProxyReleaseOutcome.LeftUserValue, env.Restore());
            Assert.Equal("http://corp-proxy:3128", EnvProxy.Read()["HTTPS_PROXY"]);
        }
        finally
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Environment", true);
            foreach (var (name, value) in before) { if (value is null) k.DeleteValue(name, false); else k.SetValue(name, value); }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void The_report_names_the_server_bypass_only_in_the_form_the_intake_takes()
    {
        string? Clean(string v) => Kvn.Services.Reports.ReportContract.CleanedSettings(new Kvn.Services.Reports.ReportSettings(ServerBypass: v))?.ServerBypass;
        Assert.Equal("alt9", Clean("alt9")); Assert.Equal("dropped", Clean("dropped")); Assert.Equal("off", Clean("off")); Assert.Equal("general_bf_32", Clean("general_bf_32"));
        Assert.Null(Clean("Alt 9")); Assert.Null(Clean("a-very-long-strategy-id")); Assert.Null(Clean(""));
        var json = Kvn.Services.Reports.ReportContract.DetailsJson(new Kvn.Services.Reports.AttemptDetails(Settings: new Kvn.Services.Reports.ReportSettings("proxy", ServerBypass: "dropped")));
        Assert.Equal("\"dropped\"", json["settings"]!["server_bypass"]!.ToJsonString());
    }
}
