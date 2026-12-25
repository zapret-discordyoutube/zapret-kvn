using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// Rows of the lists of KVN-D0A5 and KVN-4214 as the intake read them in the journals (25 and 26.12.2026), without addresses and channel names.
public class XrayRowTests
{
    const string Id = "11111111-1111-4111-8111-111111111111", Key = "Z84J2IelR9ch3k8VtlVhhs5ycBUlXA7wHBWcBrjqnAw";
    static JsonObject Row(string query, string id = Id) => LinkParser.ParseSingle($"vless://{id}@example.com:443?{query}#row").Outbound;

    [Fact]
    public void What_the_core_refuses_is_known_before_the_start()
    {
        Assert.Equal("", XrayRow.Problem(Row($"type=tcp&security=reality&pbk={Key}&sid=ab12&sni=example.com&fp=chrome&flow=xtls-rprx-vision")));
        Assert.Contains("RAW, XHTTP и gRPC", XrayRow.Problem(Row($"type=ws&security=reality&pbk={Key}&sni=example.com"))); Assert.Equal("", XrayRow.Problem(Row($"type={Uri.EscapeDataString("tcp#3🇫🇮@channel")}&security=reality&pbk={Key}&sni=example.com")));
        Assert.Contains("ключ REALITY", XrayRow.Problem(Row("type=tcp&security=reality&pbk=not-a-key&sni=example.com"))); Assert.Contains("shortId", XrayRow.Problem(Row($"type=tcp&security=reality&pbk={Key}&sid=zz&sni=example.com")));
        Assert.Contains("flow", XrayRow.Problem(Row("type=tcp&security=tls&sni=example.com&flow=xtls-rprx-direct"))); Assert.Contains("UUID", XrayRow.Problem(Row("type=ws&security=tls", "1111-1111-1111-1111-1111-1111-1111-1")));
        foreach (var name in new[] { "any-name", Id, Id.Replace("-", "") }) Assert.True(XrayRow.IsUserId(name)); foreach (var bad in new[] { "", new string('a', 31), Id + "0", Id[..^1] + "z" }) Assert.False(XrayRow.IsUserId(bad));
    }

    [Theory]
    [InlineData("tcp¬e=volt____network", "tcp")] [InlineData("tcp#🇫🇮98@channel", "tcp")] [InlineData("none", "tcp")] [InlineData("websocket", "ws")] [InlineData("ws", "ws")] [InlineData("foo", "foo")]
    public void What_is_glued_to_the_transport_is_cut_off(string written, string transport) => Assert.Equal(transport, XraySettings.TransportName(written));

    [Theory]
    [InlineData("%2Fpath", "/path")] [InlineData("%252F", "/")] [InlineData("/x", "/x")] [InlineData("PLANB_NET---PLANB_NET", null)] [InlineData("%F0%9F", null)]
    public void A_spider_page_that_would_stop_the_core_is_decoded_or_dropped(string written, string? page)
    {
        var row = Row($"type=tcp&security=reality&pbk={Key}&sni=example.com"); row["streamSettings"]!["realitySettings"]!["spiderX"] = written; Assert.Equal(page, XrayRow.RepairSpider(row)["streamSettings"]!["realitySettings"]!["spiderX"]?.ToString());
    }

    [Fact]
    public void A_whole_number_written_with_a_point_is_written_whole_and_a_real_fraction_stays()
    {
        var row = JsonNode.Parse("""{"streamSettings":{"xhttpSettings":{"path":"/5.0","extra":{"xmux":{"hKeepAlivePeriod":5.0,"half":0.5},"list":[1.0]}}}}""")!.AsObject(); var fixedUp = XrayRow.WholeNumbers(row)["streamSettings"]!["xhttpSettings"]!;
        Assert.Equal("""{"path":"/5.0","extra":{"xmux":{"hKeepAlivePeriod":5,"half":0.5},"list":[1]}}""", fixedUp.ToJsonString());
    }

    /// The start of KVN-4214: Xray closed with code 23, the path was checked past it and the person read «провайдер блокирует имя сервера».
    [Fact]
    public void A_core_that_closed_before_it_was_ready_is_not_a_silent_server()
    {
        var code = ReportBridge.CodeOf("CoreExited", new CoreExitedException("Xray", 23).Message); Assert.Equal(ReportBridge.CoreExited, code); Assert.Equal(code, ReportChecks.CoreCodeOf(code)); Assert.False(ReportProbes.NeedsPathCheck(code));
        var notice = FailureNotice.Of("line", new ReportContract.AttemptFacts(CoreCode: code), new Dictionary<string, Check>(), "провайдер блокирует имя сервера"); Assert.Equal(FailureNotice.CoreFailed, notice.Code); Assert.Contains("Сервер тут ни при чём", notice.Text);
        var refused = ReportBridge.CodeOf("ConfigRefused", "Xray не принял выбранный сервер: invalid UUID: x"); Assert.Equal(ReportBridge.ConfigRefused, refused); Assert.Contains("не приняло настройки этого сервера", FailureNotice.Of("line", new ReportContract.AttemptFacts(CoreCode: refused), new Dictionary<string, Check>(), null).Text);
        foreach (var core in new[] { "Hysteria", "NaiveProxy" }) Assert.DoesNotContain("LOCAL_", ReportBridge.CodeOf("CoreExited", new CoreExitedException(core, 1).Message));   // these two may close because of the server
        Assert.Equal("TARGET_NETWORK_TIMEOUT", ReportBridge.CodeOf("ProbeFailed", "i/o timeout"));
    }
}
