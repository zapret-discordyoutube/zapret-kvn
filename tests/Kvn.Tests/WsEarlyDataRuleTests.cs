using System.Text.Json.Nodes; using Kvn.Runtime; using Xunit;
namespace Kvn.Tests;

public class WsEarlyDataRuleTests
{
    /// The real lines of the test person: only WebSocket ones change, only their path, once; the stored line stays as it was.
    [RealDataFact]
    public void Only_the_path_of_a_WebSocket_line_changes()
    {
        int ws = 0; foreach (var (_, n) in RealData.ImportAll())
        {
            var node = PlanNode.From(n, "x"); var before = node.Outbound.ToJsonString(); var early = WsEarlyData.Apply(node); Assert.Equal(before, node.Outbound.ToJsonString());
            if (node.Outbound["streamSettings"]?["network"]?.ToString() != "ws") { Assert.Same(node, early); continue; }
            ws++; var path = early.Outbound["streamSettings"]!["wsSettings"]!["path"]!.ToString(); Assert.EndsWith("ed=2560", path); Assert.Same(early, WsEarlyData.Apply(early));
            early.Outbound["streamSettings"]!["wsSettings"]!["path"] = node.Outbound["streamSettings"]!["wsSettings"]?["path"]?.ToString() ?? "/"; Assert.Equal(before, early.Outbound.ToJsonString());
        }
        Assert.True(ws >= 10, $"{ws} WebSocket lines");
    }

    [Theory]
    [InlineData("/ws", "/ws?ed=2560")]
    [InlineData("/ws?x=1", "/ws?x=1&ed=2560")]
    [InlineData("/ws?ed=2048&x=1", "/ws?ed=2048&x=1")]
    [InlineData(null, "/?ed=2560")]
    public void The_path(string? path, string expected)
    {
        var stream = new JsonObject { ["network"] = "ws" }; if (path is not null) stream["wsSettings"] = new JsonObject { ["path"] = path };
        Assert.Equal(expected, WsEarlyData.Apply(new PlanNode("x", "x", "vless", "a.example", 443, "", new JsonObject { ["protocol"] = "vless", ["streamSettings"] = stream })).Outbound["streamSettings"]!["wsSettings"]!["path"]!.ToString());
    }
}
