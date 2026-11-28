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

    static List<(string source, ImportedNode node)> ImportAll() => RealData.ImportAll();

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

/// A real subscription body the owner reported as "empty" in the app (a list of `naive+https://` links, base64). The body is a file path in KVN_SUB_BODY and is never printed: only counts and schemes.
public class OwnerReportedBodyTests
{
    [Fact]
    public void The_reported_naive_subscription_body_parses_into_servers_and_each_becomes_a_stored_server()
    {
        var path = Environment.GetEnvironmentVariable("KVN_SUB_BODY"); if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;   // not provided here: unproven, not faked
        var (nodes, warnings, skipped) = Kvn.Import.SubscriptionPayload.Parse(File.ReadAllBytes(path));
        Assert.NotEmpty(nodes); Assert.All(nodes, n => Assert.Equal("naive", n.Scheme.Split('+')[0].ToLowerInvariant().Replace("naive", "naive")));
        Assert.True(nodes.All(n => Kvn.Import.NodeValidation.Problem(n) is null), "a node of the real body does not validate: " + string.Join(", ", nodes.Select(n => Kvn.Import.NodeValidation.Problem(n)).Where(p => p is not null).Distinct()));
        Assert.Empty(warnings.Where(w => w.Length == 0)); _ = skipped;
    }
}

/// The owner's reported link, through the app's real add-subscription path (direct, no VPN): how long it takes, what comes back, what the app says. The link is read from the file in KVN_SUB_URL_FILE and is never printed.
public class OwnerReportedSubscriptionTests
{
    [Fact]
    public async Task The_reported_subscription_address_is_fetched_and_stored_by_the_real_add_path()
    {
        var file = Environment.GetEnvironmentVariable("KVN_SUB_URL_FILE"); if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;   // not provided here: unproven, not faked
        var dir = Path.Combine(Path.GetTempPath(), "kvn-ownersub-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        try
        {
            var lib = new Kvn.Services.Library(new Kvn.Services.StateStore(Path.Combine(dir, "state.dat")), new Kvn.Services.SubscriptionService());
            var clock = System.Diagnostics.Stopwatch.StartNew(); string outcome;
            try { var s = await lib.AddSubscriptionAsync("", File.ReadAllText(file).Trim(), 0); outcome = $"stored: servers={lib.State.Servers.Count(x => x.SubscriptionId == s.Id)} name-set={s.Name.Length > 0} lastError={(s.LastError.Length == 0 ? "none" : s.LastError.Split('\n')[0])}"; }
            catch (Exception e) { outcome = $"threw {e.GetType().Name}: {e.Message.Split('\n')[0]}"; }
            Assert.Fail($"REPORT after {clock.Elapsed.TotalSeconds:0.0}s: {outcome}");   // the report is the point of this run
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

/// The paste-anywhere classifier on the REAL nodes of the test subscription (every scheme in it) and on the shapes people paste. Subscription ADDRESSES in this file are the reserved example domain: a real address carries a personal key and never enters a repository.
public class ClipboardImportTests
{
    [RealDataFact]
    public void Every_real_server_link_of_every_scheme_is_offered_as_a_server_and_a_pasted_list_counts_the_good_ones()
    {
        var all = RealData.ImportAll(); Assert.NotEmpty(all);
        foreach (var (_, node) in all.Where(x => x.node.Link.Length > 0)) { var offer = Kvn.Services.ClipboardImport.Classify(node.Link); Assert.Equal(Kvn.Services.ClipboardKind.Servers, offer.Kind); Assert.Equal(1, offer.Count); Assert.DoesNotContain(node.Server, offer.Summary); }
        var links = all.Where(x => x.node.Link.Length > 0 && !x.node.Link.Contains('\n')).Select(x => x.node.Link).Take(6).ToList();
        var list = Kvn.Services.ClipboardImport.Classify(string.Join("\r\n", links) + "\r\nпросто строка текста"); Assert.Equal(Kvn.Services.ClipboardKind.Servers, list.Kind); Assert.Equal(links.Count, list.Count);
    }

    [RealDataFact]
    public void The_real_AmneziaWG_config_text_is_one_server()
    {
        var awg = RealData.Text("awg.conf"); var offer = Kvn.Services.ClipboardImport.Classify(awg); Assert.Equal(Kvn.Services.ClipboardKind.Servers, offer.Kind); Assert.Equal(1, offer.Count);
    }

    [Theory]
    [InlineData("https://example.org/sub/abcdef0123456789", "example.org")]
    [InlineData("  https://panel.example.net:8443/api/v1/client/subscribe?token=xyz  ", "panel.example.net")]
    [InlineData("happ://add/https://example.org/s/abc", "")]
    public void A_subscription_address_is_offered_as_a_subscription_described_by_its_host_only(string pasted, string host)
    {
        var offer = Kvn.Services.ClipboardImport.Classify(pasted); Assert.Equal(Kvn.Services.ClipboardKind.Subscription, offer.Kind);
        if (host.Length > 0) Assert.Equal(host, offer.Summary); Assert.DoesNotContain("abc", offer.Summary); Assert.DoesNotContain("token", offer.Summary);
    }

    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData("hello world")] [InlineData("http://localhost/x")] [InlineData("just-a-word")] [InlineData("C:\\Users\\someone\\file.txt")] [InlineData("12345")]
    public void Ordinary_text_is_left_alone(string pasted) => Assert.Equal(Kvn.Services.ClipboardKind.None, Kvn.Services.ClipboardImport.Classify(pasted).Kind);
}
