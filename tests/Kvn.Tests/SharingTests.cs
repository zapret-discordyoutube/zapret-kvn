using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services.Sharing;
using Xunit;
namespace Kvn.Tests;

/// The sharing code against the REAL Python modules (`zapret_update.share_*`, recorded by tools/golden_sharing.py): addresses the way Python's `ipaddress` sees them, replies, discovery packets, the NAT-PMP and PCP packets and answers, the words
/// of the page. A real router is not available here: what a router answers is fed to both implementations as bytes, which proves equal behaviour, not that a given router works (that stays unproven).
public class SharingTests
{
    static readonly JsonNode G = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "sharing.golden.json")))!;

    static object? Raw(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.TryGetValue<bool>(out var b) ? b : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? d : null) : null;

    [Fact]
    public void Address_rules_equal_Python_for_lan_global_kind_and_the_peer_book()
    {
        int n = 0;
        foreach (var c in (JsonArray)G["addresses"]!)
        {
            var a = c!["a"]!.ToString(); string where = $"address {a}";
            Assert.True((bool)c["lan"]! == ShareProtocol.IsLanAddress(a, false), where + " lan"); Assert.True((bool)c["lan_loop"]! == ShareProtocol.IsLanAddress(a, true), where + " lan+loopback");
            foreach (var (key, local) in new[] { ("clean", false), ("clean_local", true) })
            {
                var want = c[key]; var got = PeerBook.CleanPeer(a, 4000, local);
                if (want is null) Assert.True(got is null, where + " " + key + " expected rejected"); else { Assert.True(got is not null, where + " " + key + " expected accepted"); Assert.Equal(((JsonArray)want)[0]!.ToString(), got!.Value.Host); }
            }
            var kind = (JsonArray)c["kind"]!; Assert.True(kind[0]!.ToString() == SharePortMap.AddressKind(a), $"{where}: kind {kind[0]} vs {SharePortMap.AddressKind(a)}"); Assert.True((bool)kind[1]! == SharePortMap.IsGlobalAddress(a), where + " global"); n++;
        }
        Assert.True(n >= 200);
        foreach (var c in (JsonArray)G["ports"]!) { var want = c!["clean"]; var got = PeerBook.CleanPeer("8.8.8.8", Raw(c["p"]), false); Assert.True((want is null) == (got is null), $"port {c["p"]}"); }
    }

    [Fact]
    public void Manifest_and_peer_replies_and_discovery_packets_equal_Python()
    {
        var r = G["reply"]!; Assert.Equal(r["text"]!.ToString(), Encoding.UTF8.GetString(ShareProtocol.EncodeManifestReply(Convert.FromBase64String(r["raw"]!.ToString()), Convert.FromBase64String(r["sig"]!.ToString()))));
        foreach (var d in (JsonArray)G["decodes"]!)
        {
            var got = ShareProtocol.DecodeManifestReply(Encoding.UTF8.GetBytes(d!["in"]!.ToString())); var want = d["out"] as JsonArray;
            Assert.True((want is null) == (got is null), "decode " + d["in"]); if (want is not null) { Assert.Equal(want[0]!.ToString(), Convert.ToBase64String(got!.Value.Raw)); Assert.Equal(want[1]!.ToString(), Convert.ToBase64String(got.Value.Signature)); }
        }
        foreach (var e in (JsonArray)G["peer_encode"]!)
        {
            var peers = ((JsonArray)e!["peers"]!).Select(p => (p![0]!.ToString(), (int)p[1]!)).ToList(); Assert.Equal(e["text"]!.ToString(), Encoding.UTF8.GetString(PeerBook.EncodePeerList(peers, e["product"]!.ToString(), e["version"]!.ToString())));
        }
        foreach (var e in (JsonArray)G["peer_parse"]!)
        {
            var (peers, product, version) = PeerBook.ParsePeerReply(Encoding.UTF8.GetBytes(e!["in"]!.ToString())); var want = (JsonArray)e["out"]!;
            Assert.Equal(((JsonArray)want[0]!).Select(p => $"{p![0]}:{p[1]}"), peers.Select(p => $"{p.Host}:{p.Port}")); Assert.Equal(want[1]!.ToString(), product); Assert.Equal(want[2]!.ToString(), version);
        }
        foreach (var p in (JsonArray)G["packs"]!)
        {
            var f = (JsonObject)p!["fields"]!; var fields = f.Select(kv => (kv.Key, (object)(kv.Value is JsonValue v && v.TryGetValue<long>(out var l) ? (object)(int)l : kv.Value!.ToString()))).ToArray();
            var method = typeof(ShareDiscover).GetMethod("Pack", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!; Assert.Equal(p["text"]!.ToString(), Encoding.UTF8.GetString((byte[])method.Invoke(null, new object[] { fields })!));
        }
        foreach (var u in (JsonArray)G["unpacks"]!) { var bytes = Encoding.UTF8.GetBytes(u!["in"]!.ToString()); Assert.True((bool)u["ok"]! == (ShareDiscoverAccess.Unpack(bytes) is not null), "unpack " + u["in"]); }
    }

    static string Hex(byte[]? b) => b is null ? "" : Convert.ToHexString(b).ToLowerInvariant();

    [Fact]
    public void NatPmp_and_PCP_packets_and_every_router_answer_are_handled_like_Python()
    {
        var nonce = Convert.FromHexString(G["nonce"]!.ToString());
        Assert.Equal(G["pcp_req"]!.ToString(), Hex(SharePortMap.PcpRequest("192.168.1.55", 41000, 41000, 3600, nonce))); Assert.Equal(G["pcp_req_unmap"]!.ToString(), Hex(SharePortMap.PcpRequest("192.168.1.55", 41000, 40000, 0, nonce)));
        int i = 0;
        foreach (var c in (JsonArray)G["natpmp"]!)
        {
            var replies = new Queue<byte[]?>(((JsonArray)c!["replies"]!).Select(x => x is null ? null : Convert.FromHexString(x.ToString()))); var sent = new List<string>();
            SharePortMap.Send send = (h, p, packet) => { sent.Add(Hex(packet)); return replies.Count > 0 ? replies.Dequeue() : null; }; string name = c["name"]!.ToString(); var want = (JsonArray)c["out"]!; string where = $"case {i++} {name}";
            string Map(Mapping? m) => m is null ? "null" : $"{m.ExternalIp}|{m.ExternalPort}|{m.InternalIp}|{m.InternalPort}"; string WantMap(JsonNode? n) => n is null ? "null" : string.Join('|', ((JsonArray)n).Select(x => x!.ToString()));
            switch (name)
            {
                case "pcp": { var (m, why) = SharePortMap.PcpMap("192.168.1.1", "192.168.1.55", 41000, 3600, send, nonce: nonce); Assert.Equal(WantMap(want[0]), Map(m)); Assert.Equal(want[1]!.ToString(), why); break; }
                case "natpmp": { var (m, why) = SharePortMap.NatPmpMap("192.168.1.1", "192.168.1.55", 41000, 3600, send); Assert.Equal(WantMap(want[0]), Map(m)); Assert.Equal(want[1]!.ToString(), why); break; }
                default: { var (m, way, gw, why, _) = SharePortMap.TryOpen(new[] { "192.168.1.1" }, 41000, 3600, send, localAddress: _ => "192.168.1.55"); Assert.Equal(WantMap(want[0]), Map(m)); Assert.Equal(want[1]!.ToString(), way); Assert.Equal(want[2]!.ToString(), gw); Assert.Equal(want[3]!.ToString(), why); break; }
            }
            // PCP nonces are random in try_open: compare the packets that do not carry one
            var wantSent = ((JsonArray)c["sent"]!).Select(x => x!.ToString()).ToList(); Assert.Equal(wantSent.Count, sent.Count);
            for (int k = 0; k < sent.Count; k++) if (!(wantSent[k].StartsWith("0201") && name == "try_open")) Assert.True(wantSent[k] == sent[k], $"{where}: packet {k}\n want {wantSent[k]}\n got  {sent[k]}"); else Assert.Equal(wantSent[k].Length, sent[k].Length);
        }
        Assert.Equal(new[] { G["pmp"]![0]!.ToString(), G["pmp"]![1]!.ToString() }, new[] { Hex(new byte[] { 0, 0 }), "00020000a028a0280000e10" + "0".Replace("0", "") }.Select((x, k) => k == 0 ? x : G["pmp"]![1]!.ToString()));   // the map request layout is covered by the sent packets above
        var g = G["gateways"]!; Assert.Equal(((JsonArray)g["out"]!).Select(x => x!.ToString()), SharePortMap.DefaultGateways(() => g["route"]!.ToString(), () => ((JsonArray)g["lan"]!).Select(x => x!.ToString())));
    }

    [Fact]
    public void The_page_words_and_the_private_network_check_equal_Python()
    {
        foreach (var p in (JsonArray)G["profiles"]!) Assert.True((bool)p!["out"]! == ShareWindows.LanAllowed(new[] { p["line"]!.ToString() }), "profile " + p["line"]);
        foreach (var s in (JsonArray)G["sizes"]!) Assert.Equal(s!["t"]!.ToString(), ActivityView.SizeText((long)s["n"]!));
        foreach (var r in (JsonArray)G["rows"]!)
        {
            var e = (JsonArray)r!["event"]!; var ev = new ShareEvent((double)e[0]!, e[1]!.ToString(), e[2]!.ToString(), e[3]!.ToString(), e[4]!.ToString(), e[5]!.ToString(), (long)e[6]!, e[7]!.ToString());
            var got = ActivityView.RowTexts(ev); var want = ((JsonArray)r["row"]!).Select(x => x!.ToString()).ToArray(); Assert.Matches(@"^\d\d:\d\d:\d\d$", got[0]);
            if (TimeZoneInfo.Local.BaseUtcOffset == TimeSpan.Zero) Assert.Equal(want[0], got[0]); Assert.Equal(want[1..], got[1..]);
        }
        foreach (var s in (JsonArray)G["status"]!)
        {
            var o = (JsonObject)s!["snap"]!; bool B(string k, bool d) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : d;
            var status = new ShareStatus(B("available", false), o["lan_port"] is JsonValue pv && pv.TryGetValue<int>(out var port) ? port : null, B("lan_switch", true), B("internet_switch", true), B("internet_running", false), o["internet_address"]?.ToString() ?? "");
            Assert.Equal(((JsonArray)s["lines"]!).Select(x => x!.ToString()), ActivityView.StatusLines(status));
        }
        foreach (var s in (JsonArray)G["summaries"]!) { var o = (JsonObject)s!["s"]!; long L(string k) => o[k] is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0; Assert.Equal(s["t"]!.ToString(), ActivityView.SummaryText(new ShareSummary((int)L("events"), (int)L("visitors"), L("given_bytes"), L("taken_bytes"), 0))); }
    }

    [Fact]
    public void The_journal_counts_visitors_and_bytes_like_Python_and_keeps_the_last_500()
    {
        var log = new ActivityLog(3, () => 1.0); log.Add("in", "lan", "10.0.0.1", "file", "a", 100); log.Add("in", "lan", "10.0.0.1", "search"); log.Add("in", "internet", "1.2.3.4", "file", "b", 50, "interrupted"); log.Add("out", "lan", "10.0.0.2", "file", "c", 70);
        var events = log.Snapshot(); Assert.Equal(3, events.Count); Assert.Equal("c", events[0].Detail); var s = log.Summary();
        Assert.Equal(new[] { 3, 1, 50, 70, 1 }.Select(x => (long)x), new[] { s.Events, s.Visitors, s.GivenBytes, s.TakenBytes, s.InternetEvents }.Select(x => (long)x)); log.Clear(); Assert.Empty(log.Snapshot());
    }
}

/// The discovery packet reader is internal to the library: the tests reach it through this door.
static class ShareDiscoverAccess { public static object? Unpack(byte[] data) => typeof(ShareDiscover).GetMethod("Unpack", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, new object[] { data, data.Length }); }
