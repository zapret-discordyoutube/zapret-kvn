using System.Text.Json.Nodes;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The short breaks of a line, held to the contract of 2026-12-31; the same cases as Android `LinePausesTest`.
public class LinePausesTests
{
    /// The shape of the core's answer with the breaks of the probe of 2026-12-31, 18:35 MSK: 12.5 s, 6.9 s and 2.6 s.
    const string Said = """{"proxy":{"watched":180,"steps":[1,1,1,0],"udp_only":1,"tcp_only":1,"beside_dead":0,"beside_unknown":3,"broken":0,"longest":12500}}""";
    const string Calm = """{"proxy":{"watched":600,"steps":[0,0,0,0],"udp_only":0,"tcp_only":0,"beside_dead":0,"beside_unknown":0,"broken":0,"longest":0}}""";

    [Fact]
    public void An_hour_of_a_line_is_told_as_agreed()
    {
        var t = new LinePausesTracker(); Assert.Empty(t.Observe("s", LinePauses.Parse(Said)["proxy"], 1)); var window = Assert.Single(t.Observe("s", LinePauses.Parse(Calm)["proxy"], 3601));
        var record = new LinePausesRecord(new string('a', 32), new ServerRef("srv-1", "vless", "hop-2"), "ab12", 1_798_731_328_000, window, "grpc", "ethernet", "1.0.42", "tok"); Assert.True(record.IsValid); var json = record.Json("install", "zapret-kvn", "windows", "direct");
        Assert.Equal(new[] { "app", "beside_dead", "beside_unknown", "broken", "install_id", "key_fp", "kind", "longest_s", "network_token", "network_type", "observed_at", "pauses", "product", "report_id", "schema", "sent_via", "server_id", "tcp_only", "transport", "udp_only", "via", "watched_s", "window_s" }, json.Select(kv => kv.Key).Order(StringComparer.Ordinal));
        Assert.Equal("line_pauses 1 3600 780 12 3", string.Join(' ', new[] { "kind", "schema", "window_s", "watched_s", "longest_s", "beside_unknown" }.Select(k => json[k]!.ToString()))); Assert.Equal("""{"s2":1,"s5":1,"s10":1,"s23":0}""", json["pauses"]!.ToJsonString());
    }

    [Fact]
    public void A_window_without_a_break_is_told_and_one_without_traffic_is_not()
    {
        var t = new LinePausesTracker(); t.Observe("s", LinePauses.Parse(Calm)["proxy"], 1); Assert.Equal(0, Assert.Single(t.Take(700)).Pauses.Count); t.Observe("s", null, 1); Assert.Empty(t.Take(3700)); t.Observe("s", LinePauses.Parse(Said)["proxy"], 1); Assert.Empty(t.Take(31));
    }

    [Fact]
    public void What_is_not_that_report_is_nothing()
    {
        foreach (var text in new[] { null, "", "null", "[]", """{"proxy":{"watched":1}}""", """{"proxy":{"watched":1,"steps":[1]}}""" }) Assert.Empty(LinePauses.Parse(text));
        Assert.False(new LinePausesRecord(new string('a', 32), new ServerRef("s", "vless", ""), "", 0, new("s", 600, LinePauses.Parse(Said)["proxy"]), "xhttp", "wifi", "1.0.42").IsValid); Assert.Equal("grpc ws tcp quic tcp", string.Join(' ', new[] { "grpc", "ws", "xhttp", "udp", "tcp" }.Select(LinePausesRecord.TransportOf)));
    }
}
