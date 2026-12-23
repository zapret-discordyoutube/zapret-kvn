using Kvn.Import;
namespace Kvn.Services;

public enum ClipboardKind { None, Subscription, Servers }

/// What was found in the clipboard. `Text` is what the add dialog is pre-filled with; `Count` is how many servers; `Summary` is a safe description (a subscription is described by its host only: the address carries a personal key).
public sealed record ClipboardOffer(ClipboardKind Kind, string Text, int Count, string Summary);

/// Decides whether pasted text is something the app can add, for the paste-anywhere shortcut: a subscription address (any provider's panel, a launcher link of Happ / INCY / v2RayTun, an encrypted `happ://crypt` link) or server links of ANY protocol the importer
/// knows (VLESS, VMess, Trojan, Shadowsocks, Hysteria and Hysteria2, TUIC, SOCKS, HTTP, Naive, a raw JSON outbound, a WireGuard or AmneziaWG config), one or many.
/// It only looks: nothing is added or fetched until the person confirms.
public static class ClipboardImport
{
    public const int MaxChars = 256 * 1024, MaxLines = 2000;

    public static ClipboardOffer None { get; } = new(ClipboardKind.None, "", 0, "");

    public static ClipboardOffer Classify(string? clipboard)
    {
        var text = (clipboard ?? "").Trim(); if (text.Length == 0 || text.Length > MaxChars) return None;
        // a WireGuard / AmneziaWG config is several lines and one server
        if (LinkParser.LooksLikeWireGuardConf(text)) return Valid(text) ? new ClipboardOffer(ClipboardKind.Servers, text, 1, "конфиг WireGuard / AmneziaWG") : None;
        // one JSON document (a raw outbound, naive's own config.json) is one server, however many lines it takes
        if (text.StartsWith('{')) return Valid(text) ? new ClipboardOffer(ClipboardKind.Servers, text, 1, "конфиг сервера (JSON)") : None;
        var lines = LinkParser.SplitLines(text).Select(l => l.Trim()).Where(l => l.Length > 0).Take(MaxLines + 1).ToList(); if (lines.Count == 0 || lines.Count > MaxLines) return None;
        // one line that is an address: a subscription
        if (lines.Count == 1 && IsSubscriptionAddress(lines[0])) return new ClipboardOffer(ClipboardKind.Subscription, lines[0], 0, HostOf(lines[0]));
        // lines that are server links (some may be junk: they are skipped, the count says how many are good)
        var good = lines.Where(Valid).ToList();
        return good.Count == 0 ? None : new ClipboardOffer(ClipboardKind.Servers, string.Join("\n", good), good.Count, good.Count == 1 ? SchemeOf(good[0]) : $"{good.Count} серверов");
    }

    /// An http(s) address with a real host, a launcher or add link of a client, or an encrypted Happ link.
    public static bool IsSubscriptionAddress(string line)
    {
        if (line.Any(char.IsWhiteSpace)) return false;
        if (HappCrypt.IsHappCryptLink(line)) return true;
        var u = UrlSplit.Parse(line);
        if (u.Scheme is "http" or "https") return !string.IsNullOrEmpty(u.Hostname) && u.Hostname!.Contains('.');
        if (u.Scheme is "happ" or "incy" or "v2raytun") return true;
        return false;
    }

    static bool Valid(string line)
    {
        // an http(s):// address is an HTTP proxy only when it names a port and has no path (`http://user:pass@host:8080`); with a path it is a page or a subscription, never a server
        var u = UrlSplit.Parse(line); if (u.Scheme is "http" or "https" && (u.Port is null || u.Path.Length > 1)) return false;
        try { var n = LinkParser.ParseSingle(line); return NodeValidation.Problem(n) is null; }
        catch (Exception e) when (e is LinkParseException or NotPortedException or ArgumentException or FormatException or InvalidOperationException) { return false; }
    }

    static string SchemeOf(string link) { var s = UrlSplit.Parse(link).Scheme; return s.Length == 0 ? "сервер" : s; }
    static string HostOf(string address) { var u = UrlSplit.Parse(address); return u.Hostname is { Length: > 0 } h ? h : u.Scheme + "://…"; }
}
