using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text;
using Kvn.Domain;
using Kvn.Import;
using Xunit;
namespace Kvn.Tests;

public class RealSubscriptionImportTests
{
    static string H(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    static string CoreName(ProtocolCore c) => c switch { ProtocolCore.SingBox => "sing-box", ProtocolCore.Xray => "xray", ProtocolCore.Hysteria => "hysteria", ProtocolCore.Amnezia => "amnezia", _ => "naive" };

    static List<(string source, ImportedNode node)> ImportAll()
    {
        var all = new List<(string, ImportedNode)>();
        foreach (var src in new[] { "vless", "hysteria2" }) { var (nodes, _, _) = SubscriptionPayload.Parse(RealData.Body(src)); all.AddRange(nodes.Select(n => (src, n))); }
        all.Add(("awg", LinkParser.ParseSingle(RealData.Text("awg.conf")))); return all;
    }

    [RealDataFact]
    public void Same_number_of_nodes_per_source_as_the_python_importer()
    {
        var golden = RealData.LoadGolden(); var mine = ImportAll();
        foreach (var src in new[] { "vless", "hysteria2", "awg" })
            Assert.True(golden.Count(g => g.source == src) == mine.Count(m => m.source == src), $"node count differs for source '{src}': python {golden.Count(g => g.source == src)}, c# {mine.Count(m => m.source == src)}");
    }

    [RealDataFact]
    public void Every_real_node_has_the_same_shape_as_in_python()
    {
        var golden = RealData.LoadGolden(); var mine = ImportAll(); Assert.Equal(golden.Count, mine.Count);
        var problems = new List<string>();
        for (int i = 0; i < golden.Count; i++)
        {
            var g = golden[i]; var (src, n) = mine[i];
            if (g.source != src) problems.Add($"#{i}: source");
            if (g.scheme != n.Scheme) problems.Add($"#{i}: scheme");
            if (g.id != H($"{n.Scheme}|{n.Server}|{n.Port}")) problems.Add($"#{i}: server/port");
            if (g.name != H(n.Name)) problems.Add($"#{i}: name");
            if (g.has_link != (n.Link.Length > 0)) problems.Add($"#{i}: link");
            if (g.core != CoreName(ProtocolOwner.Of(n.Info))) problems.Add($"#{i}: protocol core");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} of {golden.Count} nodes differ: " + string.Join("; ", problems.Take(12)));
    }

    [RealDataFact]
    public void Every_real_outbound_equals_the_python_outbound()
    {
        var py = JsonNode.Parse(RealData.Text("outbounds.json"))!.AsArray(); var mine = ImportAll(); Assert.Equal(py.Count, mine.Count);
        var problems = new List<string>();
        for (int i = 0; i < py.Count; i++) problems.AddRange(JsonDiff.Paths(py[i], mine[i].node.Outbound, $"#{i}[{mine[i].source}]"));
        Assert.True(problems.Count == 0, $"{problems.Count} differences in {py.Count} outbounds: " + string.Join("; ", problems.Take(20)));
    }
}
