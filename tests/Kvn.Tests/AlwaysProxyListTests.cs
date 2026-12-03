using System.Text.Json.Nodes;
using Xunit;
namespace Kvn.Tests;

/// The domains that always go through the VPN (owner 2026-11-13: googlevideo.com and friends, even with a Russian address) are ONE canonical file kept byte-identical in both apps: `shared/always-proxy-domains.json` here and
/// `android/shared/always-proxy-domains.json` (Android's `scripts/check-shared-routing-list.sh` compares the two before a release). This proves the shipped template carries every suffix to the tunnel.
public class AlwaysProxyListTests
{
    [Fact]
    public void Every_suffix_of_the_shared_list_goes_to_the_tunnel_in_the_shipped_template()
    {
        var list = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "always-proxy-domains.json")))!;
        var suffixes = list["suffixes"]!.AsArray().Select(s => s!.GetValue<string>()).ToList(); Assert.NotEmpty(suffixes);
        var template = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "default.json")))!;
        var toProxy = template["route"]!["rules"]!.AsArray().OfType<JsonObject>().Where(r => r["outbound"]?.GetValue<string>() == "proxy" && r["domain_suffix"] is JsonArray)
            .SelectMany(r => r["domain_suffix"]!.AsArray().Select(s => s!.GetValue<string>())).ToHashSet();
        var missing = suffixes.Where(s => !toProxy.Contains(s)).ToList();
        Assert.True(missing.Count == 0, "suffixes of the shared list that the template does not send to the tunnel: " + string.Join(", ", missing));
    }
}
