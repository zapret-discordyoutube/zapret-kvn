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

    /// The same recorded subscription with the names Xray gave the fields later (`method`, `rawSettings`, REALITY `password`) and as a list of whole configs with `remarks`, one server in each: the form Happ and v2rayN take.
    [Fact]
    public void A_list_of_whole_configs_with_the_newer_field_names_gives_the_same_servers_under_their_own_names()
    {
        var bytes = Convert.FromBase64String(Bodies().First(b => b!["label"]!.ToString() == "xray-array")!["body_b64"]!.ToString()); var before = SubscriptionPayload.Parse(bytes); var docs = new JsonArray(); int renamed = 0;
        foreach (var o in JsonNode.Parse(bytes)!.AsArray().OfType<JsonObject>())
        {
            var c = (JsonObject)o.DeepClone(); Flatten(c); var title = "Сервер " + c["tag"]; c["tag"] = "proxy";
            if (c["streamSettings"] is JsonObject stream) renamed += Rename(stream, "network", "method") + Rename(stream, "tcpSettings", "rawSettings") + (stream["realitySettings"] is JsonObject reality ? Rename(reality, "publicKey", "password") : 0);
            docs.Add(new JsonObject { ["remarks"] = title, ["outbounds"] = new JsonArray(c, new JsonObject { ["protocol"] = "freedom", ["tag"] = "direct" }) });
        }
        var after = SubscriptionPayload.Parse(Encoding.UTF8.GetBytes(docs.ToJsonString())); Assert.True(renamed >= 5, $"the corpus must use the renamed fields ({renamed})"); Assert.Equal(before.nodes.Count, after.nodes.Count);
        foreach (var (a, b) in before.nodes.Zip(after.nodes))
        {
            Assert.Equal(("Сервер " + a.Name, a.Scheme, a.Server, a.Port), (b.Name, b.Scheme, b.Server, b.Port)); if (a.Scheme != "hysteria2") Assert.Empty(JsonDiff.Paths(a.Outbound, b.Outbound).Where(p => !p.StartsWith("$.tag")));
        }
        static int Rename(JsonObject at, string from, string to) { if (!at.TryGetPropertyValue(from, out var v) || v is null) return 0; at.Remove(from); at[to] = v; return 1; }
    }

    /// Masking stores `mux`, the core of 26.12.22 reads `settings.multiplex`: every corpus server of the Xray shape with each preset form of mux.
    [Fact]
    public void Mux_of_a_stored_server_reaches_the_core_as_multiplex()
    {
        var records = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "plans.golden.json")))!["records"]!.AsArray(); int seen = 0, trojan = 0;
        foreach (var link in records.Select(r => r!["link"]!.ToString()).Distinct())
        {
            ImportedNode node; try { node = LinkParser.ParseSingle(link); } catch (LinkParseException) { continue; }
            if (node.Scheme is not ("vless" or "vmess" or "trojan")) continue;
            foreach (var (mux, want) in new[]
            {
                ("""{"enabled":true,"concurrency":8,"xudpConcurrency":16,"xudpProxyUDP443":"reject"}""", """{"maxInnerConns":128,"xudpMaxInnerConns":16,"xudpProxyUDP443":"reject"}"""),
                ("""{"enabled":true,"concurrency":-1,"xudpConcurrency":16,"xudpProxyUDP443":"allow"}""", """{"xudpMaxInnerConns":16,"xudpProxyUDP443":"allow"}"""),
                ("""{"enabled":true,"concurrency":-1,"xudpConcurrency":-1}""", null),
                ("""{"enabled":false,"concurrency":8}""", (string?)null),
            })
            {
                var stored = (JsonObject)node.Outbound.DeepClone(); stored["mux"] = JsonNode.Parse(mux); var core = XrayOutbound.ForCore(stored); Assert.False(core.ContainsKey("mux")); Assert.True(stored.ContainsKey("mux"));
                if (node.Scheme == "trojan") { Assert.Null(core["settings"]!["multiplex"]); trojan++; } else { Assert.Equal(want, core["settings"]!["multiplex"]?.ToJsonString()); seen++; }
            }
        }
        Assert.True(seen >= 8 && trojan > 0, $"the corpus must hold VLESS or VMess and Trojan servers ({seen}, {trojan})");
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

    /// Two names of a transport that Xray does not read, found in the reports of 1.0.12 («unknown transport protocol: none»): the servers of the recorded links, renamed the way those panels write them, must reach the core as the same servers.
    [Fact]
    public void A_transport_under_another_clients_name_reaches_the_core_under_its_own()
    {
        int seen = 0;
        foreach (var rec in Bodies())
        {
            var bytes = Convert.FromBase64String(rec!["body_b64"]!.ToString());
            List<ImportedNode> nodes; try { nodes = SubscriptionPayload.Parse(bytes).nodes; } catch (SubscriptionParseException) { continue; }   // the corpus holds bodies without a usable server too
            foreach (var node in nodes)
            {
                if (node.Outbound["streamSettings"] is not JsonObject stream || stream["network"]?.ToString() is not ("tcp" or "ws")) continue;
                var renamed = (JsonObject)node.Outbound.DeepClone(); renamed["streamSettings"]!["network"] = stream["network"]!.ToString() == "ws" ? "websocket" : "none";
                Assert.Empty(JsonDiff.Paths(XrayOutbound.ForCore(node.Outbound), XrayOutbound.ForCore(renamed))); seen++;
            }
        }
        Assert.True(seen > 0);
    }
    [Theory]
    [InlineData("chacha20-poly1305", "chacha20-ietf-poly1305")]
    [InlineData("AEAD_CHACHA20_POLY1305", "chacha20-ietf-poly1305")]
    [InlineData("aead_aes_256_gcm", "aes-256-gcm")]
    [InlineData("xchacha20-poly1305", "xchacha20-ietf-poly1305")]
    [InlineData("plain", "none")]
    [InlineData("2022-blake3-aes-128-gcm", "2022-blake3-aes-128-gcm")]
    public void A_shadowsocks_cipher_is_written_the_way_the_core_reads_it(string stored, string core) => Assert.Equal(core, XraySettings.ShadowsocksMethod(stored));

    /// The name of the code page of every region .NET knows, the ones without code pages among them: reading the answer of schtasks must not end the start of the app.
    [Fact]
    public void Every_region_has_a_way_to_read_the_answer_of_schtasks()
    {
        foreach (var page in System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.AllCultures).Select(c => c.TextInfo.OEMCodePage).Append(1).Append(0).Append(65001).Distinct()) Assert.Equal("<Task>", Kvn.Services.Autostart.OemText(page).GetString("<Task>"u8));
    }
}
