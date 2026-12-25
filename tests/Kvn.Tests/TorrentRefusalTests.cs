using System.Text.Json.Nodes;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The real plans of the corpus (the shipped template with the real servers' shapes): what the core is started with differs from them only by the refusals of a torrent. The same cases as Android `TorrentRefusalTest`.
public class TorrentRefusalTests
{
    static List<JsonObject> Plans() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!["records"]!.AsArray().Where(r => r!["error"] is null).Select(r => (JsonObject)r!["plan"]!["singbox_config"]!).ToList();
    static JsonArray Rules(JsonObject config) => config["route"]!["rules"]!.AsArray();

    [Fact]
    public void Every_plan_gets_only_the_refusals_and_a_second_pass_changes_nothing()
    {
        int refused = 0; foreach (var plan in Plans())
        {
            var before = plan.DeepClone(); var made = TorrentRefusal.Apply((JsonObject)plan.DeepClone()); refused += Rules(made).Count(TorrentRefusal.IsOwn);
            Assert.True(JsonNode.DeepEquals(made, TorrentRefusal.Apply((JsonObject)made.DeepClone())));
            foreach (var own in Rules(made).Where(TorrentRefusal.IsOwn).ToList()) Rules(made).Remove(own); Assert.True(JsonNode.DeepEquals(before, made));
        }
        Assert.True(refused > 10, $"the corpus has plans that end at a server ({refused})");
    }

    [Fact]
    public void What_the_template_sends_directly_stays_direct_and_a_rule_of_the_person_to_a_server_refuses_a_torrent_first()
    {
        var plan = Plans().First(p => Rules(p).OfType<JsonObject>().Any(r => r["protocol"]?.ToString() == "bittorrent")); var server = plan["route"]!["final"]!.ToString();
        var own = new JsonObject { ["process_name"] = new JsonArray("qbittorrent.exe"), ["port"] = new JsonArray(80, 6881), ["action"] = "route", ["outbound"] = server, ["udp_timeout"] = "30s" }; var names = new JsonObject { ["domain_suffix"] = new JsonArray("example.org"), ["action"] = "route", ["outbound"] = server };
        Rules(plan).Insert(Rules(plan).Count, own); Rules(plan).Add(names); var rules = Rules(TorrentRefusal.Apply(plan)).OfType<JsonObject>().ToList();
        int direct = rules.FindIndex(r => r["protocol"]?.ToString() == "bittorrent"), at = rules.FindIndex(r => r["udp_timeout"] is not null), named = rules.FindIndex(r => r["domain_suffix"]?.ToJsonString() == "[\"example.org\"]");
        Assert.True(TorrentRefusal.IsOwn(rules[at - 1])); Assert.Equal("{\"process_name\":[\"qbittorrent.exe\"],\"port\":[80,6881]}", rules[at - 1]["rules"]![0]!.ToJsonString()); Assert.False(TorrentRefusal.IsOwn(rules[named - 1]));
        Assert.True(TorrentRefusal.IsOwn(rules[^1])); Assert.Equal("direct", rules[direct]["outbound"]!.ToString()); Assert.True(direct < at);
    }
}
