using System.Text.Json;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The shapes of the field journal of a Discord call (2026-12-25): the voice on UDP 19295, its signalling and pages on TCP, QUIC of a page.
public class TalkFlowsTests
{
    static string Flow(string id, string network, string port, string chain = "\"__app_hybrid_relay_a\",\"proxy\"", long up = 90_000, long down = 120_000) => "{\"id\":\"" + id + "\",\"upload\":" + up + ",\"download\":" + down + ",\"chains\":[" + chain + "],\"metadata\":{\"network\":\"" + network + "\",\"destinationIP\":\"104.29.155.189\",\"destinationPort\":\"" + port + "\"}}";

    [Fact]
    public void A_call_lives_on_and_the_downloads_are_asked_again()
    {
        var all = new[] { Flow("voice", "udp", "19295"), Flow("ntp", "udp", "123", up: 48, down: 48), Flow("signal", "tcp", "443"), Flow("quic", "udp", "443"), Flow("dns", "udp", "53"), Flow("direct", "tcp", "443", "\"direct\""), Flow("slot", "tcp", "443", "\"__slot_youtube\",\"proxy\"") };
        using var doc = JsonDocument.Parse("{\"connections\":[" + string.Join(',', all) + "]}"); var said = TalkFlows.Of(doc.RootElement, chain => !chain.Contains("__slot_youtube"));
        Assert.Equal(new[] { "signal", "quic", "dns" }, said.Close); Assert.Equal(1, said.Talks);
    }

    [Fact]
    public void Nothing_known_closes_nothing() { using var doc = JsonDocument.Parse("{\"connections\":null}"); Assert.Empty(TalkFlows.Of(doc.RootElement, _ => true).Close); }
}
