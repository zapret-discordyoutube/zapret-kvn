using System.Text.Json.Nodes;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// The real AmneziaWG config of the test person with a short list of networks (the published ones of Telegram), as split-tunnel configs carry.
public class WireGuardAllowedIpsTests
{
    static readonly string[] Telegram = { "149.154.160.0/20", "91.108.4.0/22" };
    internal static string WithList() => string.Join('\n', RealData.Text("awg.conf").Split('\n').Select(l => l.TrimStart().StartsWith("AllowedIPs", StringComparison.OrdinalIgnoreCase) ? "AllowedIPs = " + string.Join(", ", Telegram) : l));
    static List<string> Allowed(JsonObject endpoint) => ((JsonArray)endpoint["peers"]![0]!["allowed_ips"]!).Select(x => x!.ToString()).ToList();

    [RealDataFact]
    public void The_only_peer_takes_every_address_and_the_stored_server_is_not_touched()
    {
        var node = PlanNode.From(Kvn.Import.LinkParser.ParseSingle(WithList()), "awg-list"); var runtime = (JsonObject)node.Outbound.DeepClone();
        Assert.True(WireGuardAllowedIps.Widen(runtime)); Assert.Equal(new[] { "0.0.0.0/0" }, Allowed(runtime)); Assert.Equal(Telegram, Allowed(node.Outbound));
        Assert.False(WireGuardAllowedIps.Widen(runtime), "nothing left to change");
        var two = (JsonObject)node.Outbound.DeepClone(); ((JsonArray)two["peers"]!).Add(two["peers"]![0]!.DeepClone());
        Assert.False(WireGuardAllowedIps.Widen(two), "with several peers the list picks the peer"); Assert.Equal(Telegram, Allowed(two));
    }
}
