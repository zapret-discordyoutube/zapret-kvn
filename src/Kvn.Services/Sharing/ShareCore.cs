using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Services.Updates;
namespace Kvn.Services.Sharing;

/// A computer that has this version: `Tls` is true for neighbours over the internet (they talk TLS), false for the local network (plain HTTP).
public sealed record Neighbour(string Host, int Port, bool Tls = false);

/// One entry of the sharing journal (port of `zapret_update/share_activity.py`). `Direction`: in = they asked us, out = we went; `Via`: lan | internet; `What`: search | file | peers | manifest | request;
/// `Result`: ok | interrupted | refused | busy | not_found | failed. The peer's port is not kept: it is random and means nothing.
public sealed record ShareEvent(double When, string Direction, string Via, string Peer, string What, string Detail, long Size, string Result);

public sealed record ShareSummary(int Events, int Visitors, long GivenBytes, long TakenBytes, int InternetEvents);

/// Who came to us and whom we went to: the last 500 events, in memory only while the program runs (addresses of other computers are never written to disk).
public sealed class ActivityLog(int limit = ActivityLog.Limit, Func<double>? now = null)
{
    public const int Limit = 500;
    readonly Queue<ShareEvent> _events = new(); readonly object _lock = new(); readonly int _limit = Math.Max(limit, 1); readonly Func<double> _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);

    public void Add(string direction, string via, string peer, string what, string detail = "", long size = 0, string result = "ok")
    {
        var e = new ShareEvent(_now(), direction, via, peer.Length > 64 ? peer[..64] : peer, what, detail.Length > 200 ? detail[..200] : detail, Math.Max(size, 0), result);
        lock (_lock) { _events.Enqueue(e); while (_events.Count > _limit) _events.Dequeue(); }
    }
    /// Newest first.
    public List<ShareEvent> Snapshot() { lock (_lock) { var list = _events.ToList(); list.Reverse(); return list; } }
    public void Clear() { lock (_lock) _events.Clear(); }
    public ShareSummary Summary()
    {
        var events = Snapshot(); var visitors = events.Where(e => e.Direction == "in" && e.What != "search").Select(e => e.Peer).Distinct().Count();
        return new(events.Count, visitors, events.Where(e => e.Direction == "in" && e.Result is "ok" or "interrupted").Sum(e => e.Size), events.Where(e => e.Direction == "out" && e.Result == "ok").Sum(e => e.Size), events.Count(e => e.Via == "internet"));
    }
}

/// Words of the page «Кто подключается»: a journal event becomes a table row (port of `share_activity_view.py`).
public static class ActivityView
{
    public static string SizeText(long size) => size <= 0 ? "—" : size < 1024 ? $"{size} Б" : size < 1024 * 1024 ? $"{PyNumber.Fixed(size / 1024.0, 0)} КБ" : $"{PyNumber.Fixed(size / 1048576.0, 1)} МБ";
    public static string ClockText(double when) => DateTimeOffset.FromUnixTimeMilliseconds((long)(when * 1000)).ToLocalTime().ToString("HH:mm:ss");

    public static string WhatText(ShareEvent e) => e.What switch
    {
        "search" => "Вопрос в сети: у кого есть версия?", "file" => $"Файл {(e.Detail.Length > 0 ? e.Detail : "?")}", "peers" => "Обмен адресами", "manifest" => "Подписанный список выпуска", _ => "Посторонний запрос",
    };

    public static string ResultText(ShareEvent e)
    {
        if (e.Result == "ok") return e.What is "search" or "peers" or "manifest" && e.Direction == "in" ? "отвечено" : e.Direction == "in" ? "отдано" : "получено";
        return e.Result switch { "interrupted" => "прервано", "refused" => "отказано", "busy" => "заняты", "not_found" => "нет такого", "failed" => "сбой", _ => e.Result };
    }

    /// Time, who to whom, from where, address, what, size, result.
    public static string[] RowTexts(ShareEvent e) => new[] { ClockText(e.When), e.Direction == "in" ? "К вам" : "От вас", e.Via == "internet" ? "Интернет" : "Локальная сеть", e.Peer, WhatText(e), SizeText(e.Size), ResultText(e) };

    public static List<string> StatusLines(ShareStatus s)
    {
        if (!s.Available) return new() { "Раздача ещё не запускалась: она стартует через минуту после запуска программы." };
        var lines = new List<string>
        {
            s.LanPort is > 0 ? $"Раздача по локальной сети: включена, порт {s.LanPort}" : s.LanSwitch ? "Раздача по локальной сети: не работает" : "Раздача по локальной сети: выключена",
            s.InternetRunning ? $"Раздача через интернет: включена, ваш адрес для других — {(s.InternetAddress.Length > 0 ? s.InternetAddress : "?")}" : s.InternetSwitch ? "Раздача через интернет: не работает" : "Раздача через интернет: выключена",
        };
        return lines;
    }

    public static string SummaryText(ShareSummary s) => $"Обращений: {s.Events} · разных гостей: {s.Visitors} · отдано: {SizeText(s.GivenBytes)} · получено: {SizeText(s.TakenBytes)}";
}

/// What the page shows: the state of both sharings, the latest words of the service and the journal.
public sealed record ShareStatus(bool Available, int? LanPort = null, bool LanSwitch = true, bool InternetSwitch = true, bool InternetRunning = false, string InternetAddress = "", IReadOnlyList<string>? Notes = null, IReadOnlyList<ShareEvent>? Events = null, ShareSummary? Summary = null)
{
    public static readonly ShareStatus None = new(false);
}

/// Protocol constants and the address rules shared by the server, the finder and the clients (ports of `share_serve`, `share_manifest`, `share_peers`, `share_discover`).
public static class ShareProtocol
{
    public const string FileRoute = "/zapret-share/1/file/", ManifestRoute = "/zapret-share/1/manifest", PeersRoute = "/zapret-share/1/peers", UserAgent = "ZapretShare/1";
    public const string Magic = "zapret-share"; public const int Protocol = 1;
    /// Each product has its own discovery port: this app and the Python apps on one computer do not disturb each other.
    public const int DiscoveryPortGui = 47811, DiscoveryPortKvn = 47812, DiscoveryPortNext = 47813;
    public const int MaxPacket = 512, MaxNeighbours = 8, MaxReplyBase = 4 * 1024 * 1024 * 4 / 3 + 4096;

    // ---- addresses, the way Python's `ipaddress` sees them ----
    static readonly (string Net, int Bits)[] PrivateV4 =
    {
        ("0.0.0.0", 8), ("10.0.0.0", 8), ("127.0.0.0", 8), ("169.254.0.0", 16), ("172.16.0.0", 12), ("192.0.0.0", 24), ("192.0.0.170", 31), ("192.0.2.0", 24), ("192.168.0.0", 16), ("198.18.0.0", 15), ("198.51.100.0", 24), ("203.0.113.0", 24), ("240.0.0.0", 4), ("255.255.255.255", 32),
    };
    static readonly (string Net, int Bits)[] PrivateV6 =
    {
        ("::1", 128), ("::", 128), ("::ffff:0:0", 96), ("64:ff9b:1::", 48), ("100::", 64), ("2001::", 23), ("2001:db8::", 32), ("2002::", 16), ("3fff::", 20), ("fc00::", 7), ("fe80::", 10),
    };
    static readonly (string Net, int Bits)[] NotPrivateV6 = { ("2001:1::1", 128), ("2001:1::2", 128), ("2001:3::", 32), ("2001:4:112::", 48), ("2001:20::", 28), ("2001:30::", 28) };

    static bool InNet(IPAddress address, string net, int bits)
    {
        var a = address.GetAddressBytes(); var n = IPAddress.Parse(net).GetAddressBytes(); if (a.Length != n.Length) return false;
        for (int i = 0; i < bits; i++) if (((a[i >> 3] ^ n[i >> 3]) & (0x80 >> (i & 7))) != 0) return false;
        return true;
    }

    /// `ipaddress.ip_address(text)`: strict (no shorthand, no leading zeros, no spaces), null when Python would raise. An IPv6 scope id (`%eth0`) is accepted and dropped here.
    public static IPAddress? ParseStrict(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Any(c => c > 127 || char.IsWhiteSpace(c) || c is '/' or '[' or ']')) return null;
        var scope = text.IndexOf('%'); if (scope >= 0) { if (!text.Contains(':') || scope == text.Length - 1 || text.IndexOf('%', scope + 1) >= 0) return null; text = text[..scope]; }   // a scope id (`fe80::1%eth0`) belongs to IPv6 only; the caller keeps it
        if (text.Contains(':')) { var addr = IPAddress.TryParse(text, out var v6) ? v6 : null; return addr is { AddressFamily: AddressFamily.InterNetworkV6 } ? addr : null; }
        var parts = text.Split('.'); if (parts.Length != 4) return null; var bytes = new byte[4];
        for (int i = 0; i < 4; i++) { var p = parts[i]; if (p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit) || (p.Length > 1 && p[0] == '0') || int.Parse(p) > 255) return null; bytes[i] = (byte)int.Parse(p); }
        return new IPAddress(bytes);
    }

    static IPAddress Unmap(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    // an IPv4-mapped IPv6 address answers like the IPv4 address inside it (Python 3.13: `is_private`, `is_global`, `is_link_local` delegate to `ipv4_mapped`)
    public static bool IsPrivate(IPAddress address)
    {
        address = Unmap(address);
        if (address.AddressFamily == AddressFamily.InterNetwork) return PrivateV4.Any(n => InNet(address, n.Net, n.Bits)) && !(InNet(address, "192.0.0.9", 32) || InNet(address, "192.0.0.10", 32));
        return PrivateV6.Any(n => InNet(address, n.Net, n.Bits)) && !NotPrivateV6.Any(n => InNet(address, n.Net, n.Bits));
    }
    public static bool IsLinkLocal(IPAddress address) => Unmap(address).AddressFamily == AddressFamily.InterNetwork ? InNet(Unmap(address), "169.254.0.0", 16) : InNet(address, "fe80::", 10);
    public static bool IsGlobal(IPAddress address) => (address = Unmap(address)).AddressFamily == AddressFamily.InterNetwork ? !InNet(address, "100.64.0.0", 10) && !IsPrivate(address) : !IsPrivate(address);

    /// An address from the local network: private or link-local, not the internet.
    public static bool IsLanAddress(string text, bool allowLoopback = false)
    {
        var scope = text.IndexOf('%'); var address = ParseStrict(scope >= 0 ? text[..scope] : text); if (address is null) return false;
        address = Unmap(address); if (IPAddress.IsLoopback(address)) return allowLoopback;
        return IsPrivate(address) || IsLinkLocal(address);
    }

    // ---- the signed list of a release, as neighbours hand it over (`share_manifest`) ----
    public static byte[] EncodeManifestReply(byte[] raw, byte[] signature) => Encoding.UTF8.GetBytes(new JsonObject { ["manifest"] = Convert.ToBase64String(raw), ["signature"] = Convert.ToBase64String(signature) }.ToJsonString());

    public static (byte[] Raw, byte[] Signature)? DecodeManifestReply(byte[] data)
    {
        if (data.Length > MaxReplyBase) return null;
        try
        {
            if (JsonNode.Parse(new UTF8Encoding(false, true).GetString(data)) is not JsonObject body) return null;
            string Text(string key) => body[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new FormatException();
            byte[] Strict(string text) { if (text.Length % 4 != 0 || !System.Text.RegularExpressions.Regex.IsMatch(text, "^[A-Za-z0-9+/]*={0,2}$")) throw new FormatException(); return Convert.FromBase64String(text); }
            var raw = Strict(Text("manifest")); var signature = Strict(Text("signature"));
            return raw.Length == 0 || raw.Length > ReleaseManifest.MaxManifestBytes || signature.Length == 0 || signature.Length > 1024 ? null : (raw, signature);
        }
        catch (Exception e) when (e is JsonException or FormatException or DecoderFallbackException or InvalidOperationException) { return null; }
    }
}
