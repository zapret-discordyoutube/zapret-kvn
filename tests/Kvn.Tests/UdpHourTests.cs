using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The hourly numbers of UDP over NaiveProxy, held to the contract of 2026-12-29; the same cases as Android `UdpHourTest`.
public class UdpHourTests
{
    /// What the core said after a talk with a public STUN server through the server program of the exits (2026-12-29).
    const string Real = """{"active":1,"opened":1,"failed":0,"reconnects":0,"ended":{"client":0,"idle":0,"removed":0},"bytes_up":800,"bytes_down":1280,"packets_up":40,"packets_down":40,"wait":[40,0,0,0],"open":[415],"rtt":[3,2,3,8,4],"rtt_asked":5}""";
    const string Quiet = """{"active":0,"opened":0,"failed":0,"reconnects":0,"ended":{"client":1,"idle":0,"removed":0},"bytes_up":0,"bytes_down":0,"packets_up":0,"packets_down":0,"wait":[0,0,0,0],"open":null,"rtt":null,"rtt_asked":0}""";

    [Fact]
    public void An_hour_of_a_line_is_told_as_agreed()
    {
        var t = new UdpHourTracker(); Assert.Empty(t.Observe("s", UdpNumbers.Parse(Real)!, 0, 1)); Assert.Empty(t.Observe("s", UdpNumbers.Parse(Real)! with { Reconnects = 1 }, 90, 1800)); var window = Assert.Single(t.Observe("s", UdpNumbers.Parse(Quiet)!, 0, 3601));
        var record = new UdpHourRecord(new string('a', 32), new ServerRef("srv-1", "naive", "hop-2"), "ab12", 1_798_000_000_000, window, "ethernet", "1.0.34"); Assert.True(record.IsValid); var json = record.Json("install", "zapret-kvn", "windows", "direct");
        Assert.Equal(new[] { "app", "bytes_down", "bytes_up", "download_beside_s", "ended", "failed", "install_id", "key_fp", "kind", "network_type", "observed_at", "open_ms_p50", "open_ms_p95", "opened", "packets_down", "packets_up", "product", "reconnects", "report_id", "rtt_answered", "rtt_asked", "rtt_ms_p50", "rtt_ms_p95", "schema", "sent_via", "server_id", "via", "wait_ms", "window_s" }, json.Select(kv => kv.Key).Order(StringComparer.Ordinal));
        string Of(JsonNode o, params string[] keys) => string.Join(' ', keys.Select(k => o[k]!.ToString()));
        Assert.Equal("udp_hour 1 3600 2 1 80 1600 90 10 10 3 8 415", Of(json, "kind", "schema", "window_s", "opened", "reconnects", "packets_up", "bytes_up", "download_beside_s", "rtt_asked", "rtt_answered", "rtt_ms_p50", "rtt_ms_p95", "open_ms_p95")); Assert.Equal("1 0 0", Of(json["ended"]!, "client", "idle", "removed")); Assert.Equal("80 0 0 0", Of(json["wait_ms"]!, "le20", "le100", "le500", "more"));
    }

    [Fact]
    public void A_line_without_sockets_and_a_short_session_are_not_told()
    {
        Assert.Null(UdpNumbers.Parse("")); Assert.Null(UdpNumbers.Parse(null)); var t = new UdpHourTracker(); t.Observe("s", UdpNumbers.Parse(Quiet)!, 0, 1); Assert.Empty(t.Take(3700)); t.Observe("s", UdpNumbers.Parse(Real)!, 0, 1); Assert.Empty(t.Take(31));
    }
}
