using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Services;
namespace Kvn.Core;

/// Stored (real) servers and subscriptions to what the screens show. All the knowledge about what a link means stays in the importer: this only reads the result.
public static class ServerMapper
{
    public static ServerItem From(StoredServer s, string group, int number)
    {
        var o = s.Outbound; var proto = Proto(s, o);
        return new ServerItem
        {
            Id = number, StoredId = s.Id, Manual = s.SubscriptionId.Length == 0, Name = CleanName(s.Name), Core = CoreName(s, o), Group = group, Proto = proto, Address = s.Server, Port = s.Port, LinkText = s.Link, Favorite = s.Favorite,
            Country = Country(s.Name), City = "", Sni = Sni(o), Transport = Transport(o),
        };
    }

    public static SubscriptionItem From(StoredSubscription s, int nodes)
    {
        var left = s.ExpiresAt is { } e ? e.Date - DateTime.Now.Date : (TimeSpan?)null; int days = left is { } l ? (int)l.TotalDays : int.MaxValue;
        return new SubscriptionItem
        {
            Id = s.Id, Name = s.Name, Url = Host(s.Url), Nodes = nodes, Status = s.LastError.Length > 0 ? "Ошибка" : "Обновлено", Updated = s.UpdatedAt is { } t ? t.ToString("dd.MM HH:mm") : "не обновлялась",
            Traffic = s.TotalBytes > 0 ? $"{Gb(s.UsedBytes)} из {Gb(s.TotalBytes)}" : "—", Expires = s.ExpiresAt is { } ex ? "до " + ex.ToString("dd.MM.yyyy") : "бессрочно",
            HasTraffic = s.TotalBytes > 0, TrafficPercent = s.TotalBytes > 0 ? Math.Clamp(s.UsedBytes * 100.0 / s.TotalBytes, 0, 100) : 0,
            ExpiresNote = days < 0 ? "срок истёк" : days <= 14 ? (days == 0 ? "заканчивается сегодня" : $"осталось {days} дн.") : "", ExpiresSoon = days <= 3, Auto = s.AutoUpdate,
        };
    }

    static string CoreName(StoredServer s, JsonObject o) => ProtocolOwner.Of(new NodeInfo(s.Scheme, o["protocol"]?.ToString(), o["type"]?.ToString(), (o["streamSettings"] as System.Text.Json.Nodes.JsonObject)?["security"]?.ToString())) switch
    {
        ProtocolCore.Xray => "Xray", ProtocolCore.Hysteria => "Hysteria", ProtocolCore.Amnezia => "Amnezia", ProtocolCore.Naive => "Naive", _ => "sing-box",
    };

    /// The flag emoji at the start of a name is drawn by Windows as two letters: the country column shows a real flag image instead.
    static string CleanName(string name)
    {
        var t = (name ?? "").Trim(); if (Country(t) == "—") return t;
        int skip = 0; for (int i = 0; i < 2 && skip < t.Length; i++) skip += char.IsSurrogatePair(t, skip) ? 2 : 1;
        var rest = t[skip..].Trim(); return rest.Length > 0 ? rest : t;
    }

    static string Gb(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} ГБ" : $"{b / (double)(1L << 20):0} МБ";
    static string Host(string url) { try { return new Uri(url).Host + "/…"; } catch (UriFormatException) { return "…"; } }

    /// "VLESS", "VLESS Reality", "VMess WS", ...: the protocol and what makes the connection different (transport / security) from the Xray stream settings.
    static string StreamLabel(string name, JsonObject o)
    {
        var ss = o["streamSettings"] as JsonObject; var net = ss?["network"]?.ToString(); var sec = ss?["security"]?.ToString();
        return net == "xhttp" ? name + " XHTTP" : sec == "reality" ? name + " Reality" : net switch { "ws" => name + " WS", "grpc" => name + " gRPC", "httpupgrade" => name + " HTTPUpgrade", "tcp" or null => name, _ => name + " " + net };
    }

    static string Proto(StoredServer s, JsonObject o)
    {
        switch (s.Scheme.ToLowerInvariant())
        {
            case "vless": return StreamLabel("VLESS", o);
            case "vmess": return StreamLabel("VMess", o);
            case "trojan": return StreamLabel("Trojan", o);
            case "hy2" or "hysteria2": return "Hysteria2";
            case "hysteria": return "Hysteria";
            case "wireguard" or "awg" or "amneziawg": return o["amnezia"] != null || o["jc"] != null ? "AmneziaWG" : "WireGuard";
            case "ss" or "shadowsocks": return "Shadowsocks"; case "tuic": return "TUIC"; case "naive" or "naive+https": return "Naive";
            case "socks": return "SOCKS"; case "http" or "https": return "HTTP";
            case "anytls": return "AnyTLS";
            default: return s.Scheme;
        }
    }

    static string Sni(JsonObject o) => o["streamSettings"]?["realitySettings"]?["serverName"]?.ToString() ?? o["streamSettings"]?["tlsSettings"]?["serverName"]?.ToString() ?? o["tls"]?["server_name"]?.ToString() ?? "";
    static string Transport(JsonObject o) => o["streamSettings"]?["network"]?.ToString() ?? "udp";

    /// Two regional-indicator symbols at the start of a name are a flag emoji: "🇳🇱 Amsterdam" → "nl".
    public static string Country(string name)
    {
        var t = (name ?? "").TrimStart(); if (t.Length < 4) return "—";
        int a = char.ConvertToUtf32(t, 0); if (a < 0x1F1E6 || a > 0x1F1FF) return "—";
        int b = char.ConvertToUtf32(t, char.IsSurrogatePair(t, 0) ? 2 : 1); if (b < 0x1F1E6 || b > 0x1F1FF) return "—";
        return new string(new[] { (char)('a' + a - 0x1F1E6), (char)('a' + b - 0x1F1E6) });
    }
}
