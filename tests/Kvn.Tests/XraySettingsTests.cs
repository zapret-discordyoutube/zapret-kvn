using System.Text;
using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The two ways to write a server for Xray (`Kvn.Domain.XraySettings`): the app stores the nested one, the core gets the flat one, an imported subscription may bring either.
/// The flat plans themselves are compared with the recorded corpora in CorpusPlanTests and WarpTests; the corpora were rewritten by `tools/golden_xray_flat.py`, not by this code.
public class XraySettingsTests
{
    static JsonArray Bodies() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "bodies.golden.json")))!.AsArray();
    static int Flatten(JsonNode? node)
    {
        int n = 0;
        if (node is JsonObject o)
        {
            if (o["protocol"] is not null && o["settings"] is JsonObject s && (s["vnext"] ?? s["servers"]) is JsonArray) { XraySettings.ToFlat(o); if (s["address"] is not null) n++; }
            foreach (var v in o.Select(kv => kv.Value).ToList()) n += Flatten(v);
        }
        else if (node is JsonArray a) foreach (var v in a.ToList()) n += Flatten(v);
        return n;
    }

    /// A provider whose panel moved to the new Xray hands the same servers over in the flat form. Until 1.0.12 every one of them was dropped with «не содержит адрес или порт».
    [Fact]
    public void A_subscription_in_the_flat_form_gives_the_same_servers_as_in_the_nested_one()
    {
        int bodies = 0, servers = 0;
        foreach (var rec in Bodies())
        {
            var bytes = Convert.FromBase64String(rec!["body_b64"]!.ToString()); JsonNode? json; try { json = JsonNode.Parse(Encoding.UTF8.GetString(bytes)); } catch (System.Text.Json.JsonException) { continue; }
            var flat = json!.DeepClone(); int turned = Flatten(flat); if (turned == 0) continue;
            var before = SubscriptionPayload.Parse(bytes); var after = SubscriptionPayload.Parse(Encoding.UTF8.GetBytes(flat.ToJsonString()));
            Assert.Equal(before.nodes.Count, after.nodes.Count); Assert.Equal(before.skipped, after.skipped); Assert.Equal(before.warnings, after.warnings);
            foreach (var (a, b) in before.nodes.Zip(after.nodes))
            {
                Assert.Equal((a.Name, a.Scheme, a.Server, a.Port), (b.Name, b.Scheme, b.Server, b.Port)); Assert.Empty(JsonDiff.Paths(a.Outbound, b.Outbound));
            }
            bodies++; servers += turned;
        }
        Assert.True(bodies >= 2 && servers >= 4, $"the corpus must hold Xray subscriptions (bodies {bodies}, servers {servers})");
    }

    [Fact]
    public void Every_corpus_server_survives_the_way_to_the_core_and_back_and_the_stored_one_is_not_touched()
    {
        var records = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!["records"]!.AsArray(); int seen = 0;
        foreach (var link in records.Select(r => r!["link"]!.ToString()).Distinct())
        {
            ImportedNode node; try { node = LinkParser.ParseSingle(link); } catch (LinkParseException) { continue; }
            if (node.Outbound["settings"] is not JsonObject s || (s["vnext"] ?? s["servers"]) is null) continue;
            var stored = node.Outbound.ToJsonString(); var flat = XrayOutbound.ForCore(node.Outbound); Assert.Equal(stored, node.Outbound.ToJsonString());
            var settings = flat["settings"]!.AsObject(); Assert.False(settings.ContainsKey("vnext") || settings.ContainsKey("servers") || settings.ContainsKey("users")); Assert.Equal(node.Server, settings["address"]!.ToString());
            Assert.Empty(JsonDiff.Paths(node.Outbound["settings"], XraySettings.ToNested((JsonObject)flat.DeepClone())["settings"])); Assert.Equal(Desync.ServerHosts(node.Outbound), Desync.ServerHosts(flat)); seen++;
        }
        Assert.True(seen >= 8, $"the corpus must hold servers of the Xray shape ({seen})");
    }
}
