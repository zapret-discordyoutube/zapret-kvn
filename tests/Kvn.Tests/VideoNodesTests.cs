using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// `corpus/video-nodes.real.json`: four answers of `/connections` of the patched core with three connections to a real YouTube cache node (2026-12-25): one answered request (204), one spare connection, one request the node never answered.
public class VideoNodesTests
{
    static readonly JsonElement[] Real = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "video-nodes.real.json"))).RootElement.EnumerateArray().ToArray();
    static double At(JsonElement snapshot) => 1000 + snapshot.GetProperty("at").GetDouble();

    [Fact]
    public void Three_real_connections_give_one_window_with_one_unanswered_request()
    {
        var tracker = new VideoNodeTracker(); foreach (var s in Real) Assert.Empty(tracker.Observe(s, _ => "main", At(s)));
        var window = Assert.Single(tracker.Take(1000 + 1200)); Assert.Equal(("main", 1200), (window.ServerId, window.WindowSec));
        Assert.Equal(new VideoNodeFact("sn-5hne6nsy", Flows: 3, Requests: 2, Unanswered: 1, Bytes: 11448, ActiveMs: 0, HandshakeP50: 602), Assert.Single(window.Nodes));
        Assert.Empty(tracker.Take(5000));
    }

    [Fact]
    public void A_window_closes_by_itself_and_a_short_one_is_dropped()
    {
        var tracker = new VideoNodeTracker(windowSec: 300); tracker.Observe(Real[1], _ => "main", 1000); Assert.Single(tracker.Observe(Real[2], _ => "main", 1301)); Assert.Empty(tracker.Take(1302));
        tracker.Observe(Real[1], _ => "main", 2000); Assert.Empty(tracker.Take(2059)); Assert.Empty(new VideoNodeTracker().Observe(Real[3], _ => null, 1));
    }

    [Theory]
    [InlineData("rr4---sn-5hne6nsr.googlevideo.com", "sn-5hne6nsr")]
    [InlineData("RR4.SN-oj5hn5-5u.googlevideo.com.", "sn-oj5hn5-5u")]
    [InlineData("redirector.googlevideo.com", null)]
    [InlineData("sn-secret.example.com", null)]
    public void Only_cache_nodes_are_named(string host, string? node) => Assert.Equal(node, VideoNodeTracker.NodeOf(host));

    /// The same shape as Android `VideoNodesTest` and the intake contract.
    [Fact]
    public void The_record_has_the_agreed_fields_and_nothing_about_sites_or_people()
    {
        var record = new VideoNodesRecord("0123456789abcdef0123456789abcdef", new ServerRef("rusina", "vless"), "", 1_798_192_000_000, 1800, new[] { new VideoNodeFact("sn-5hne6nsy", 2, 2, 0, 12_067_724, 20_615, 500, 500, 1_238) }, "1.0.22");
        Assert.True(record.IsValid); Assert.False((record with { Nodes = Array.Empty<VideoNodeFact>() }).IsValid);
        var json = record.Json("fedcba9876543210fedcba9876543210", "ZapretKVN", "windows", "direct");
        Assert.Equal(new[] { "kind", "schema", "install_id", "report_id", "app", "sent_via", "server_id", "product", "observed_at", "window_s", "nodes" }.Order(), json.Select(kv => kv.Key).Order());
        Assert.Equal(new[] { "node", "flows", "requests", "unanswered", "bytes", "active_ms", "resets", "wait_ms_p50", "wait_ms_max", "handshake_ms_p50" }.Order(), json["nodes"]![0]!.AsObject().Select(kv => kv.Key).Order());
    }

    /// Before the times of the core three spare connections of the player (up to 4 KB, no request) called a working cluster dead and moved the server.
    [Fact]
    public void Spare_connections_do_not_make_a_cluster_dead_and_unanswered_requests_do()
    {
        static List<JsonNode?> Three(JsonElement real, int index) => Enumerable.Range(0, 3).Select(i => { var c = JsonNode.Parse(real.GetProperty("connections")[index].GetRawText())!; c["id"] = "c" + i; c["download"] = 948L; return (JsonNode?)c; }).ToList();
        int spare = Enumerable.Range(0, 3).First(i => Real[3].GetProperty("connections")[i].GetProperty("times").GetProperty("req").GetInt32() == 0), hung = Enumerable.Range(0, 3).First(i => Real[3].GetProperty("connections")[i].GetProperty("times") is var t && t.TryGetProperty("pend", out _) && !t.TryGetProperty("got", out _));
        var quiet = new DeadVideoClusterTracker(); quiet.Observe(0, Three(Real[3], spare)); Assert.Empty(quiet.Observe(20, Three(Real[3], spare))); Assert.Empty(quiet.ActiveDead(20));
        var dead = new DeadVideoClusterTracker(); dead.Observe(0, Three(Real[3], hung)); Assert.Equal("dead", Assert.Single(dead.Observe(20, Three(Real[3], hung))).Kind);
    }
}
