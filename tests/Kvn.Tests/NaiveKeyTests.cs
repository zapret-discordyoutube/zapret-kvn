using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Import;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Owner 2026-12-22: «добавим нормальную полноценную поддержку naive». Any key the stock client can run is read, the bot's keys exactly as before. That the stock client accepts what `ProxyUrl` writes (percent-encoded
/// credentials, no port in the key) is proven with a real key in `NaiveRealKeyFormsTests`; here is the grammar.
public class NaiveKeyTests
{
    const string Secret = "Q2xpZW50U2VjcmV0MDEyMzQ1Njc4OQ";
    static string Refusal(string key) => Assert.Throws<NaiveKeyException>(() => NaiveKey.Parse(key)).Message;

    [Fact]
    public void A_key_of_the_bot_is_read_as_before()
    {
        var k = NaiveKey.Parse($"naive+https://k-7f3a:{Secret}@q417.ru1.example.com:443?insecure-concurrency=2#%F0%9F%87%A9%F0%9F%87%AA%20Germany");
        Assert.Equal(("k-7f3a", Secret, "q417.ru1.example.com", 443, 2, "🇩🇪 Germany"), (k.ClientId, k.Secret, k.Host, k.Port, k.Concurrency, k.Name));
        Assert.Equal($"https://k-7f3a:{Secret}@q417.ru1.example.com:443", k.ProxyUrl);
        Assert.Equal(new[] { Secret, "k-7f3a" }, k.Secrets());
    }

    [Fact]
    public void A_key_of_another_provider_is_read_too()
    {
        var k = NaiveKey.Parse("naive+https://us%40er:p%3Aa%2Fss@Proxy.Example.COM?padding=true&uot=1&sni=proxy.example.com#Мой сервер");
        Assert.Equal(("us@er", "p:a/ss", "proxy.example.com", 443, 1, "Мой сервер"), (k.ClientId, k.Secret, k.Host, k.Port, k.Concurrency, k.Name));
        Assert.Equal("https://us%40er:p%3Aa%2Fss@proxy.example.com:443", k.ProxyUrl);   // encoded again: a raw «@» or «/» would cut the address
        Assert.Contains("p%3Aa%2Fss", k.Secrets());                                     // the client's own log writes it encoded
        Assert.Equal(("203.0.113.7", 8443), (NaiveKey.Parse("naive+https://u:p@203.0.113.7:8443").Host, NaiveKey.Parse("naive+https://u:p@203.0.113.7:8443").Port));
        var six = NaiveKey.Parse("naive+https://u:p@[2001:DB8:0:0::1]:443"); Assert.Equal("2001:db8::1", six.Host); Assert.Equal("https://u:p@[2001:db8::1]:443", six.ProxyUrl);
        Assert.Equal("naive-h.example.com:443", LinkParser.ParseSingle("naive+https://u:p@h.example.com").Name);   // a key without a name is still a server
    }

    [Fact]
    public void What_the_app_cannot_hand_to_the_client_is_refused_with_its_reason_and_never_shows_the_password()
    {
        Assert.Contains("QUIC", Refusal($"naive+quic://u:{Secret}@h.example.com:443#n"));
        Assert.Contains("extra-headers", Refusal($"naive+https://u:{Secret}@h.example.com?extra-headers=X-A%3A%201#n"));
        Assert.Contains("sni", Refusal($"naive+https://u:{Secret}@h.example.com?sni=other.example.com#n"));
        Assert.Contains("insecure", Refusal($"naive+https://u:{Secret}@h.example.com?insecure=1#n"));
        foreach (var bad in new[] { $"https://u:{Secret}@h.example.com#n", $"naive+https://u:{Secret}@h.example.com/path#n", $"naive+https://:{Secret}@h.example.com#n", "naive+https://u@h.example.com#n", "naive+https://h.example.com#n", $"naive+https://u:{Secret}@localhost#n",
            $"naive+https://u:{Secret}@999.1.1.1#n", $"naive+https://u:{Secret}@h.example.com:0#n", $"naive+https://u:{Secret}@h.example.com:99999#n", $"naive+https://u:{Secret}@h.example.com?insecure-concurrency=0#n", $"naive+https://u:{Secret}@h.example.com?insecure-concurrency=100#n",
            $"naive+https://u:{Secret}@h.example.com?insecure-concurrency=2&insecure-concurrency=3#n", $"naive+https://u:{Secret}@h.exa mple.com#n", $"naive+https://u:{Secret}@h.example.com#a\nb", $"naive+https://u%0A:{Secret}@h.example.com#n" })
            Assert.DoesNotContain(Secret, Refusal(bad));
    }

    [Fact]
    public void The_line_a_server_is_stored_as_gives_the_same_key_back()
    {
        foreach (var key in new[] { new NaiveKey("us@er", "p:a/s s%2F#?&+", "h.example.com", 8443, 3, "Имя #1 & ещё"), new NaiveKey("u", "п@роль", "2001:db8::1", 443, 1, "") })
            Assert.Equal(key, NaiveKey.Parse(key.ToLink()));
    }

    [Fact]
    public void Naives_own_config_file_and_a_sing_box_outbound_become_servers_of_the_stock_client()
    {
        var config = LinkParser.ParseSingle("""{ "listen": "socks://127.0.0.1:1080", "proxy": "https://us%40er:p%3Ass@h.example.com", "insecure-concurrency": 2, "log": "" }""");
        Assert.Equal(("naive", "h.example.com", 443, LinkParser.NaiveGroup), (config.Scheme, config.Server, config.Port, config.Group)); Assert.Equal("naive+https://us%40er:p%3Ass@h.example.com:443?insecure-concurrency=2", config.Link);
        var box = LinkParser.ParseSingle("""{ "type": "naive", "tag": "box one", "server": "h.example.com", "server_port": 8443, "username": "u", "password": "p@ss", "udp_over_tcp": true, "tls": { "enabled": true, "server_name": "h.example.com" } }""");
        Assert.Equal(("naive", "box one", 8443, "naive+https://u:p%40ss@h.example.com:8443#box%20one"), (box.Scheme, box.Name, box.Port, box.Link)); Assert.DoesNotContain("p@ss", box.Outbound.ToJsonString());   // the outbound stays safe to export
        foreach (var bad in new[] { """{"proxy":"quic://u:p@h.example.com"}""", """{"proxy":"https://u:p@a.example.com,https://u:p@b.example.com"}""", """{"proxy":"https://u:p@h.example.com","extra-headers":"X: 1"}""",
            """{"type":"naive","server":"h.example.com","server_port":443,"username":"u","password":"p","tls":{"enabled":true,"insecure":true}}""", """{"type":"naive","server":"h.example.com","server_port":443,"username":"u","password":"p","quic":true}""", """{"type":"naive","server":"h.example.com","server_port":443}""" })
            Assert.Throws<NaiveKeyException>(() => LinkParser.ParseSingle(bad));
    }

    [Fact]
    public void A_json_subscription_keeps_its_naive_servers_with_a_line_the_client_starts_from()
    {
        var body = """{"outbounds":[{"type":"selector","tag":"s","outbounds":["a"]},{"type":"naive","tag":"a","server":"a.example.com","server_port":443,"username":"u","password":"p1","tls":{"enabled":true}},{"type":"naive","tag":"b","server":"a.example.com","server_port":443,"username":"v","password":"p2","tls":{"enabled":true}}]}""";
        var (nodes, warnings, _) = SubscriptionPayload.Parse(System.Text.Encoding.UTF8.GetBytes(body));
        Assert.Empty(warnings); Assert.Equal(new[] { "a", "b" }, nodes.Select(n => n.Name)); Assert.All(nodes, n => Assert.Equal(n.Name, NaiveKey.Parse(n.Link).Name));   // two people of one server stay two
        Assert.Single(SubscriptionPayload.Parse(System.Text.Encoding.UTF8.GetBytes("""{"listen":"socks://127.0.0.1:1080","proxy":"https://u:p@h.example.com"}""")).nodes);
    }

    [Fact]
    public void Pasting_anywhere_knows_the_keys_and_the_config_file_of_naive()
    {
        Assert.Equal((ClipboardKind.Servers, 1), Of("naive+https://u:p@h.example.com")); Assert.Equal((ClipboardKind.Servers, 1), Of("{\n  \"listen\": \"socks://127.0.0.1:1080\",\n  \"proxy\": \"https://u:p@h.example.com\"\n}"));
        static (ClipboardKind, int) Of(string text) { var o = ClipboardImport.Classify(text); return (o.Kind, o.Count); }
    }

    [Fact]
    public void The_protocol_list_has_NaiveProxy_and_every_server_is_under_exactly_one_line()
    {
        Assert.Equal(new[] { "Все протоколы", "VLESS", "Hysteria2", "NaiveProxy", "VMess / Trojan", "WireGuard", "Прочие" }, ProtocolFilter.Names);
        string Line(string label) => ProtocolFilter.Names[Enumerable.Range(1, ProtocolFilter.Names.Length - 1).Single(i => ProtocolFilter.Matches(i, label))];
        Assert.Equal("NaiveProxy", Line("NaiveProxy")); Assert.Equal("Hysteria2", Line("Hysteria2 Gecko")); Assert.Equal("VLESS", Line("VLESS WS TLS")); Assert.Equal("VMess / Trojan", Line("Trojan TCP TLS")); Assert.Equal("WireGuard", Line("AmneziaWG"));
        foreach (var other in new[] { "Hysteria", "Shadowsocks", "TUIC", "SOCKS", "HTTP", "" }) Assert.Equal("Прочие", Line(other));
        Assert.All(new[] { "NaiveProxy", "TUIC" }, l => Assert.True(ProtocolFilter.Matches(0, l)));
        Assert.Equal("NaiveProxy", ServerMapper.From(Stored("naive+https://u:p@h.example.com#n"), "", 1).Proto);
    }
    static StoredServer Stored(string link) { var n = LinkParser.ParseSingle(link); return new StoredServer { Id = "x", Name = n.Name, Scheme = n.Scheme, Server = n.Server, Port = n.Port, Link = n.Link, OutboundJson = n.Outbound.ToJsonString(), Group = n.Group }; }
}
