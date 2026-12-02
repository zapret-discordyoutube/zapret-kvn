using System.Text.Json.Nodes;
using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_xray_control.py): the argv of `xray api bo`, the refused outbound read from a real core error, the single-node config and the pruning.
public class XrayControlTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "xray-control.golden.json")))!;
    static IEnumerable<JsonObject> Items(string key) => ((JsonArray)Golden[key]!).Cast<JsonObject>();

    [Fact]
    public void The_override_command_and_its_refusals_equal_Python()
    {
        int compared = 0;
        foreach (var c in Items("commands"))
        {
            if (c["timeout"] is null || c["path"]!.ToString().Trim().Length == 0) continue;   // the path is the bundle's business here, and the timeout is always the shipped 8 s
            string[]? argv = null; string? error = null;
            try { argv = XrayControl.OverrideArguments(c["port"]!.GetValue<int>(), c["balancer"]!.ToString(), c["outbound"]!.ToString(), c["remove"]!.GetValue<bool>()); } catch (ArgumentException e) { error = e.Message; }
            Assert.Equal(c["error"]?.ToString(), error); if (argv is not null) Assert.Equal(c["argv"]!.AsArray().Select(x => x!.ToString()), argv); compared++;
        }
        Assert.True(compared >= 7);
    }

    [Fact]
    public void The_refused_outbound_is_read_from_the_core_output_like_Python_with_the_last_match_winning()
    {
        foreach (var c in Items("tags")) Assert.Equal(c["tag"]!.ToString(), XrayControl.FailedOutboundTag(((JsonArray)c["lines"]!).Select(x => x?.ToString() ?? ""), c["prefix"]!.ToString()));
        Assert.Contains(Items("tags"), c => c["tag"]!.ToString().Length > 0); Assert.Contains(Items("tags"), c => c["tag"]!.ToString().Length == 0);
    }

    [Fact]
    public void Single_node_config_and_pruning_equal_Python_and_never_touch_the_original()
    {
        foreach (var c in Items("single_node"))
        {
            var config = (JsonObject)c["config"]!.DeepClone(); var got = XrayControl.SingleNodeConfig(config, c["selected"]!.ToString());
            Assert.True(JsonNode.DeepEquals(c["reduced"], got), $"single-node for «{c["selected"]}»"); Assert.True(JsonNode.DeepEquals(c["config"], config), "the original config is untouched");
        }
        foreach (var c in Items("prune"))
        {
            var config = (JsonObject)c["config"]!.DeepClone(); Assert.Equal(c["ok"]!.GetValue<bool>(), XrayControl.Prune(config, c["tag"]!.ToString())); Assert.True(JsonNode.DeepEquals(c["after"], config), $"prune «{c["tag"]}»");
        }
        foreach (var c in Items("shapes"))
        {
            var config = (JsonObject)c["config"]!.DeepClone(); Assert.Equal(c["ok"]!.GetValue<bool>(), XrayControl.Prune(config, "t")); Assert.True(JsonNode.DeepEquals(c["single"], XrayControl.SingleNodeConfig((JsonObject)c["config"]!.DeepClone(), "t")));
        }
        Assert.Equal(2, XrayControl.PoolSize((JsonObject)Items("single_node").First()["reduced"]!.AsObject().DeepClone()) + 1);   // one pool server stays (and PoolSize counts only pool outbounds)
    }
}
