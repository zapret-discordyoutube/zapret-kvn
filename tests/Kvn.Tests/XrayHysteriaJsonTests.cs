using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Xunit;
namespace Kvn.Tests;

/// An Xray-JSON `protocol: hysteria` (v2) server must run on the official Hysteria core, never on sing-box (owner PC 2026-12-05: «bs-fallback-1»
/// failed with «нельзя конвертировать в native sing-box outbound: protocol `hysteria`»). The inputs are the REAL Hysteria2 keys of the test person
/// (never printed) written in the Xray outbound form, and the real xray.exe must accept that form, so the test does not agree only with itself.
/// Only a key whose obfuscation Xray knows (salamander or none) has a genuine Xray form: the gecko keys (our patched Hysteria) cannot be written for Xray at all, and serve as
/// the real case of a server the core refuses. Port hopping and brutal bandwidth have no real key and stay unproven here.
[Collection("RealCores")]
public class XrayHysteriaJsonTests
{
    /// A real key's imported node written as the Xray outbound a provider would serve (Xray-core infra/conf field names; a pin instead of allowInsecure, which Xray refuses since 2026-06-01).
    static JsonObject XrayForm(ImportedNode n, string tag)
    {
        var o = n.Outbound; var tlsIn = o["tls"] as JsonObject ?? new JsonObject();
        var tls = new JsonObject { ["serverName"] = tlsIn["server_name"]?.ToString() ?? n.Server, ["alpn"] = new JsonArray("h3") };
        if (o["certificate_sha256"]?.ToString() is { Length: > 0 } pin) tls["pinnedPeerCertSha256"] = pin;
        var stream = new JsonObject { ["network"] = "hysteria", ["security"] = "tls", ["tlsSettings"] = tls, ["hysteriaSettings"] = new JsonObject { ["version"] = 2, ["auth"] = o["password"]!.ToString() } };
        if (o["obfs"] is JsonObject obfs) stream["finalmask"] = new JsonObject { ["udp"] = new JsonArray(new JsonObject { ["type"] = obfs["type"]!.ToString(), ["settings"] = new JsonObject { ["password"] = obfs["password"]!.ToString() } }) };
        return new JsonObject { ["tag"] = tag, ["protocol"] = "hysteria", ["settings"] = new JsonObject { ["version"] = 2, ["address"] = n.Server, ["port"] = n.Port }, ["streamSettings"] = stream };
    }

    static List<ImportedNode> RealKeys() => RealData.ImportAll().Where(x => x.source == "hysteria2").Select(x => x.node).ToList();
    static string Obfs(ImportedNode n) => (n.Outbound["obfs"] as JsonObject)?["type"]?.ToString() ?? "";
    /// The real keys Xray can express (no obfuscation or salamander).
    /// When the live subscription has none (2026-12-18: the owner deleted Hiphopgen, the only salamander server), the last real capture that had one, `hysteria2-salamander.body`
    /// in the real-data folder (the 2026-12-17 answer of the test person's Hysteria2 subscription), still feeds the import and Xray-accept tests; the page tests then skip through
    /// `unproven-xray-hysteria.txt`, because no server answers such a key any more.
    static List<ImportedNode> XrayExpressible()
    {
        var live = RealKeys().Where(k => Obfs(k) is "" or "salamander").ToList();
        var saved = Path.Combine(RealData.Dir, "hysteria2-salamander.body");
        if (live.Count > 0 || !File.Exists(saved)) return live;
        var (nodes, _, _) = SubscriptionPayload.Parse(File.ReadAllBytes(saved));
        return nodes.Where(k => k.Outbound["type"]?.ToString() == "hysteria2" && Obfs(k) is "" or "salamander").ToList();
    }
    static JsonObject XrayOnly(ImportedNode key)
    {
        var form = XrayForm(key, "xray-only");   // verifyPeerCertByName: Xray-only, harmless (the name the certificate is checked against anyway)
        ((JsonObject)form["streamSettings"]!["tlsSettings"]!)["verifyPeerCertByName"] = ((JsonObject)key.Outbound["tls"]!)["server_name"]!.ToString(); return form;
    }

    static (List<ImportedNode> nodes, List<string> warnings) ImportAsXraySubscription(IEnumerable<JsonObject> outbounds)
    {
        var doc = new JsonObject { ["outbounds"] = new JsonArray(outbounds.Select(o => (JsonNode)o).Append(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" }).ToArray()) };
        var (nodes, warnings, _) = SubscriptionPayload.Parse(Encoding.UTF8.GetBytes(doc.ToJsonString())); return (nodes, warnings);
    }

    [RealDataFact]
    public void Every_real_Hysteria2_key_served_as_Xray_JSON_imports_as_the_same_node_on_the_official_Hysteria_core()
    {
        var keys = XrayExpressible(); Assert.NotEmpty(keys);
        var (nodes, warnings) = ImportAsXraySubscription(keys.Select((k, i) => XrayForm(k, $"bs-fallback-{i + 1}")));
        Assert.True(nodes.Count == keys.Count, $"{nodes.Count} of {keys.Count} imported; warnings: {string.Join(" | ", warnings)}");
        var problems = new List<string>();
        for (int i = 0; i < keys.Count; i++)
        {
            var (want, got) = (keys[i], nodes[i]);
            if (got.Scheme != "hysteria2") problems.Add($"#{i}: scheme {got.Scheme}");
            if (ProtocolOwner.Of(got.Info) != ProtocolCore.Hysteria) problems.Add($"#{i}: core {ProtocolOwner.Of(got.Info)}");
            if (!got.Link.StartsWith("hy2://", StringComparison.Ordinal)) problems.Add($"#{i}: link is not hy2://");
            if (got.Name != $"bs-fallback-{i + 1}") problems.Add($"#{i}: name");
            if (got.Server != want.Server || got.Port != want.Port) problems.Add($"#{i}: server/port");
            if (!JsonNode.DeepEquals(got.Outbound, want.Outbound)) problems.Add($"#{i}: outbound differs in {string.Join(",", want.Outbound.Select(kv => kv.Key).Concat(got.Outbound.Select(kv => kv.Key)).Distinct().Where(k => !JsonNode.DeepEquals(want.Outbound[k], got.Outbound[k])))}");
        }
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [RealDataFact]
    public void A_real_key_with_a_field_only_Xray_speaks_stays_Xray_JSON_and_Xray_owns_it_never_sing_box()
    {
        var (nodes, warnings) = ImportAsXraySubscription(new[] { XrayOnly(XrayExpressible()[0]) });
        var node = Assert.Single(nodes); Assert.Empty(warnings);
        Assert.Equal("hysteria", node.Scheme); Assert.StartsWith("{", node.Link);
        Assert.Equal(ProtocolCore.Xray, ProtocolOwner.Of(node.Info));
    }

    /// The Xray form the tests feed the importer is a config the real Xray accepts (`xray run -test`), with both the converted and the Xray-only variant.
    [RealCoreFact]
    public async Task The_real_xray_accepts_the_Xray_form_of_every_real_key()
    {
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var dir = Path.Combine(Path.GetTempPath(), "kvn-xhy-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        try
        {
            var keys = XrayExpressible(); Assert.NotEmpty(keys); var failures = new List<string>();
            for (int i = 0; i < keys.Count; i++)
            {
                var cfg = Path.Combine(dir, $"c{i}.json");
                File.WriteAllText(cfg, new JsonObject { ["log"] = new JsonObject { ["loglevel"] = "warning" }, ["outbounds"] = new JsonArray(XrayForm(keys[i], "proxy"), XrayOnly(keys[i])) }.ToJsonString());
                using var p = Process.Start(new ProcessStartInfo(bundle.Xray, $"run -test -c \"{cfg}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
                var output = await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync();
                File.Delete(cfg);
                if (p.ExitCode != 0 || !output.Contains("Configuration OK")) failures.Add($"#{i}: exit {p.ExitCode} {output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim()}");
            }
            Assert.True(failures.Count == 0, string.Join(" | ", failures));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [RealXrayHysteriaPageFact]
    public Task A_real_key_served_as_Xray_JSON_brings_a_real_page_through_the_official_Hysteria_core()
    {
        var (nodes, _) = ImportAsXraySubscription(new[] { XrayForm(XrayExpressible()[0], "bs-fallback-1") });
        var node = PlanNode.From(Assert.Single(nodes), "xray-json-hy2"); Assert.Equal(ProtocolCore.Hysteria, node.Core);
        return RealCoreTests.PageThroughTunnel("xray-json-hysteria", node);
    }

    [RealXrayHysteriaPageFact]
    public Task A_real_key_with_an_Xray_only_field_brings_a_real_page_through_Xray()
    {
        var (nodes, _) = ImportAsXraySubscription(new[] { XrayOnly(XrayExpressible()[0]) });
        var node = PlanNode.From(Assert.Single(nodes), "xray-json-hysteria"); Assert.Equal(ProtocolCore.Xray, node.Core);
        return RealCoreTests.PageThroughTunnel("xray-json-hysteria-on-xray", node);
    }

    /// A real gecko key served as Xray JSON: the converter keeps it (Xray has no gecko), the real Xray refuses to build it. The connect must FAIL with the core's reason. Before the fix the refused
    /// outbound was pruned like any pool member, Xray started with an empty pool, its balancer's empty pick went to the protect outbound, and the page came back DIRECTLY with the session «Connected».
    [RealCoreFact]
    public async Task A_selected_server_the_real_Xray_refuses_fails_the_connect_instead_of_sending_traffic_outside_the_tunnel()
    {
        var gecko = RealKeys().FirstOrDefault(k => Obfs(k) == "gecko"); Assert.NotNull(gecko);
        var (nodes, _) = ImportAsXraySubscription(new[] { XrayForm(gecko, "gecko-as-xray") });
        var node = PlanNode.From(Assert.Single(nodes), "gecko-as-xray"); Assert.Equal(ProtocolCore.Xray, node.Core);
        var bundle = new CoreBundle(RealCoreFactAttribute.CoreDir); var work = Path.Combine(Path.GetTempPath(), "kvn-xhy-" + Guid.NewGuid().ToString("N")[..8]);
        var plan = RuntimePlanner.PlanProxy(SingboxContracts.Parse("default.json", RealData.Text("template.json")), node, new SystemPlanEnvironment(bundle, work), "default.json");
        await using var session = new ConnectionSession(bundle, Path.Combine(work, "runtime"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var e = await Assert.ThrowsAsync<SessionException>(() => session.StartAsync(plan, cts.Token));
        Assert.Equal("ConfigRefused", e.Kind); Assert.Contains("Xray не принял выбранный сервер", e.Message); Assert.Contains("gecko", e.Message);
        Assert.NotEqual(SessionState.Connected, session.State);
    }
}

/// The page tests of the only Xray-expressible Hysteria2 key (salamander or no obfs). When vpnbot says that key's server is down, the capture folder carries `unproven-xray-hysteria.txt`
/// with the reason and the test is skipped as an honest UNPROVEN instead of failing on a server outside this project (first used 2026-12-17: «Hiphopgen» down since 18:09 MSK, vpnbot c_vvhyx9swv5).
/// The file is removed as soon as the key answers again; the skip text names the reason, so it is visible in every run.
public sealed class RealXrayHysteriaPageFactAttribute : FactAttribute
{
    public RealXrayHysteriaPageFactAttribute()
    {
        if (!RealData.Available || !File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "sing-box.exe"))) { Skip = "no real core bundle or real test data here"; return; }
        var marker = Path.Combine(RealData.Dir, "unproven-xray-hysteria.txt");
        if (File.Exists(marker)) Skip = "UNPROVEN: " + File.ReadAllText(marker).Trim();
    }
}
