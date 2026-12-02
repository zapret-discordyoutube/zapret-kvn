using System.Text.Json;
using Xunit;
namespace Kvn.Tests;

/// Real-data gate (owner decision 2026-11-25/27): the tests run on the REAL test subscription recorded by tools/golden_nodes.py.
/// Without that folder they are skipped, an honest "unproven"; no invented fixture. Assertions carry counts and indexes only, never values.
public static class RealData
{
    public static string Dir => Environment.GetEnvironmentVariable("KVN_GOLDEN_DIR") is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "kvn-golden");
    public static bool Available => File.Exists(Path.Combine(Dir, "nodes.json"));
    public sealed record Golden(string source, string scheme, string core, string id, string name, bool has_link, bool has_outbound);
    public static List<Golden> LoadGolden() => JsonSerializer.Deserialize<List<Golden>>(File.ReadAllText(Path.Combine(Dir, "nodes.json")))!;
    public static byte[] Body(string source) => File.ReadAllBytes(Path.Combine(Dir, source + ".body"));
    public static List<(string source, Kvn.Import.ImportedNode node)> ImportAll()
    {
        var all = new List<(string, Kvn.Import.ImportedNode)>();
        foreach (var src in new[] { "vless", "hysteria2" }) { var (nodes, _, _) = Kvn.Import.SubscriptionPayload.Parse(Body(src)); all.AddRange(nodes.Select(n => (src, n))); }
        all.Add(("awg", Kvn.Import.LinkParser.ParseSingle(Text("awg.conf")))); return all;
    }
    public static string Text(string file) => File.ReadAllText(Path.Combine(Dir, file));
}

public sealed class RealDataFactAttribute : FactAttribute
{
    public RealDataFactAttribute() { if (!RealData.Available) Skip = "no real test data here (run tools/golden_nodes.py on win10, or set KVN_GOLDEN_DIR)"; }
}
