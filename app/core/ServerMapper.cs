using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Services;
namespace Kvn.Core;

/// Stored (real) servers and subscriptions to what the screens show. All the knowledge about what a link means stays in the importer: this only reads the result.
public static class ServerMapper
{
    /// RENDER MODE ONLY (`KVN_SHOT_README=1`, pictures for the public README): when set, every displayed server is masked HERE, at the one place where an item is built, so no rebuild from the library
    /// (the connection selecting its server, a refresh) can bring a real name or address back onto the screen. The stored servers and every connection stay real. Never set by the app itself.
    public static Action<ServerItem>? RenderMask;

    public static ServerItem From(StoredServer s, string group, int number)
    {
        var item = Build(s, group, number); RenderMask?.Invoke(item); return item;
    }

    static ServerItem Build(StoredServer s, string group, int number)
    {
        var o = s.Outbound; var proto = Proto(s, o);
        return new ServerItem
        {
            Id = number, StoredId = s.Id, Manual = s.SubscriptionId.Length == 0, Name = ServerNaming.WithoutFlag(s.Name), Core = CoreName(s, o), Group = group, Proto = proto, Address = s.Server, Port = s.Port, LinkText = s.Link, Favorite = s.Favorite,
            Country = Country(s.Name), City = "", Sni = Sni(o), Transport = Transport(o),
        };
    }

    public static SubscriptionItem From(StoredSubscription s, int nodes)
    {
        var left = s.ExpiresAt is { } e ? e.Date - DateTime.Now.Date : (TimeSpan?)null; int days = left is { } l ? (int)l.TotalDays : int.MaxValue;
        return new SubscriptionItem
        {
            Id = s.Id, Name = s.Name, Url = Host(s.Url), Nodes = nodes, Ended = s.EndedAt is not null, Status = s.EndedAt is not null ? RenewalWords.Title : s.LastError.Length > 0 ? "Ошибка" : "Обновлено", Updated = s.UpdatedAt is { } t ? t.ToString("dd.MM HH:mm") : "не обновлялась",
            Traffic = s.TotalBytes > 0 ? $"{Gb(s.UsedBytes)} из {Gb(s.TotalBytes)}" : "—", Expires = s.ExpiresAt is { } ex ? "до " + ex.ToString("dd.MM.yyyy") : "бессрочно",
            HasTraffic = s.TotalBytes > 0, TrafficPercent = s.TotalBytes > 0 ? Math.Clamp(s.UsedBytes * 100.0 / s.TotalBytes, 0, 100) : 0,
            ExpiresNote = days < 0 ? "срок истёк" : days <= 14 ? (days == 0 ? "заканчивается сегодня" : $"осталось {days} дн.") : "", ExpiresSoon = days <= 3, Auto = s.AutoUpdate,
            Announce = s.Announce, SupportUrl = ExternalLink.IsWeb(s.SupportUrl) ? s.SupportUrl : "", WebPageUrl = ExternalLink.IsWeb(s.WebPageUrl) ? s.WebPageUrl : "", MovedNote = s.MovedTo.Length > 0 && s.MovedAt is { } at && DateTime.UtcNow - at < TimeSpan.FromDays(3) ? $"Подписка переехала на {s.MovedTo}: ссылка обновлена сама" : "",
        };
    }

    static string CoreName(StoredServer s, JsonObject o) => ProtocolOwner.Of(new NodeInfo(s.Scheme, o["protocol"]?.ToString(), o["type"]?.ToString(), (o["streamSettings"] as System.Text.Json.Nodes.JsonObject)?["security"]?.ToString())) switch
    {
        ProtocolCore.Xray => "Xray", ProtocolCore.Hysteria => "Hysteria", ProtocolCore.Amnezia => "Amnezia", ProtocolCore.Naive => "Naive", _ => "sing-box",
    };

    static string Gb(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} ГБ" : $"{b / (double)(1L << 20):0} МБ";
    static string Host(string url) { try { return new Uri(url).Host + "/…"; } catch (UriFormatException) { return "…"; } }

    /// The FULL type of an Xray-carried line (owner 2026-11-30): protocol, transport, security and the flow that matters, e.g. «VLESS TCP Reality Vision», «VLESS WS TLS», «VLESS gRPC TLS», «Trojan TCP TLS».
    static string StreamLabel(string name, JsonObject o)
    {
        var ss = o["streamSettings"] as JsonObject; var net = (ss?["network"]?.ToString() ?? "tcp").ToLowerInvariant(); var sec = (ss?["security"]?.ToString() ?? "none").ToLowerInvariant();
        var parts = new List<string> { name, net switch { "tcp" => "TCP", "ws" => "WS", "grpc" => "gRPC", "xhttp" => "XHTTP", "splithttp" => "SplitHTTP", "httpupgrade" => "HTTPUpgrade", "kcp" or "mkcp" => "mKCP", "quic" => "QUIC", "h2" or "http" => "HTTP/2", _ => net.ToUpperInvariant() } };
        if (sec == "reality") parts.Add("Reality"); else if (sec == "tls") parts.Add("TLS");
        string flow = ""; try { flow = ((o["settings"] as JsonObject)?["vnext"] as JsonArray)?.FirstOrDefault()?["users"] is JsonArray users && users.FirstOrDefault()?["flow"] is { } f ? f.ToString() : ""; } catch (InvalidOperationException) { }
        if (flow.Contains("vision", StringComparison.OrdinalIgnoreCase)) parts.Add("Vision");
        return string.Join(' ', parts);
    }

    /// Hysteria2 says how it disguises itself: «Hysteria2 Gecko», «Hysteria2 Salamander»; without obfuscation just «Hysteria2».
    static string HysteriaLabel(JsonObject o)
    {
        var kind = o["obfs"] is JsonObject ob ? ob["type"]?.ToString() ?? "" : o["obfs"] is JsonValue v ? v.ToString() : "";
        return kind.Length == 0 || kind.Equals("none", StringComparison.OrdinalIgnoreCase) || kind.Equals("plain", StringComparison.OrdinalIgnoreCase) ? "Hysteria2" : "Hysteria2 " + char.ToUpperInvariant(kind[0]) + kind[1..].ToLowerInvariant();
    }

    static string Proto(StoredServer s, JsonObject o)
    {
        switch (s.Scheme.ToLowerInvariant())
        {
            case "vless": return StreamLabel("VLESS", o);
            case "vmess": return StreamLabel("VMess", o);
            case "trojan": return StreamLabel("Trojan", o);
            case "hy2" or "hysteria2": return HysteriaLabel(o);
            case "hysteria": return "Hysteria";
            case "wireguard" or "awg" or "amneziawg": return o["amnezia"] != null || o["jc"] != null ? "AmneziaWG" : "WireGuard";
            case "ss" or "shadowsocks": return "Shadowsocks"; case "tuic": return "TUIC"; case "naive" or "naive+https": return "NaiveProxy";
            case "socks": return "SOCKS"; case "http" or "https": return "HTTP";
            case "anytls": return "AnyTLS";
            default: return s.Scheme;
        }
    }

    static string Sni(JsonObject o) => o["streamSettings"]?["realitySettings"]?["serverName"]?.ToString() ?? o["streamSettings"]?["tlsSettings"]?["serverName"]?.ToString() ?? o["tls"]?["server_name"]?.ToString() ?? "";
    /// The outbounds of sing-box itself have no `streamSettings`: Hysteria 2 and WireGuard go over UDP, these over TCP (NaiveProxy said «udp» until 1.0.32).
    static readonly HashSet<string> OverTcp = new(StringComparer.OrdinalIgnoreCase) { "naive", "shadowsocks", "socks", "http", "anytls", "shadowtls", "ssh" };
    static string Transport(JsonObject o) => o["streamSettings"]?["network"]?.ToString() ?? o["transport"]?["type"]?.ToString() ?? (OverTcp.Contains(o["type"]?.ToString() ?? "") ? "tcp" : "udp");

    /// Two regional-indicator symbols at the start of a name are a flag emoji: "🇳🇱 Amsterdam" → "nl".
    public static string Country(string name)
    {
        var t = (name ?? "").TrimStart(); if (t.Length < 4) return "—";
        int a = char.ConvertToUtf32(t, 0); if (a < 0x1F1E6 || a > 0x1F1FF) return "—";
        int b = char.ConvertToUtf32(t, char.IsSurrogatePair(t, 0) ? 2 : 1); if (b < 0x1F1E6 || b > 0x1F1FF) return "—";
        return new string(new[] { (char)('a' + a - 0x1F1E6), (char)('a' + b - 0x1F1E6) });
    }
}
