using System.Text.RegularExpressions;
namespace Kvn.Services;

/// What a tapped or pasted link asks the app to do (owner 2026-12-27: «zapretkvn:// и happ:// и другие клиенты добавь быстрые ссылки и научим запрет квн быстрым командам»). It only reads the link. Any page can hold such a link, so nothing here is done
/// without the person: an import opens a filled form, a disconnect asks. The Android twin is `QuickLink.kt`; both are held to `shared/quick-links-cases.json`. For other programs: `docs/design/quick-links.md`.
public abstract record QuickLink
{
    /// The address of a subscription; `Name` = how to call it, when the link says.
    public sealed record Import(string Url, string? Name = null) : QuickLink { public override string ToString() => "Import"; }   // the address carries a personal key
    /// A server, or a link of another client the importer of the app reads itself.
    public sealed record Raw(string Text) : QuickLink { public override string ToString() => "Raw"; }
    public sealed record Connect : QuickLink; public sealed record Disconnect : QuickLink; public sealed record Toggle : QuickLink;
    /// Refresh every subscription.
    public sealed record Update : QuickLink;
    public sealed record Open(string Page) : QuickLink;
    public sealed record Unknown : QuickLink;

    public static readonly string[] ClientsRaw = { "happ", "incy", "v2raytun" }, Clients = { "v2rayng", "v2box", "hiddify", "sing-box", "streisand", "karing" }, Servers = { "vless", "vmess", "trojan", "ss", "hysteria", "hysteria2", "hy2", "tuic", "naive+https" };
    public static readonly string[] Pages = { "home", "subscriptions", "servers", "services", "routing", "devices", "masking", "diagnostics", "updates", "settings" };
    const int MaxChars = 8192, MaxName = 80;
    static readonly Regex PlainAddress = new("^url=([a-z][a-z0-9+.-]*://.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), AddressInPath = new("https(?:://|%3a%2f%2f).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static QuickLink Parse(string? link)
    {
        var text = (link ?? "").Trim(); if (text.Length is 0 or > MaxChars || !Clean(text)) return new Unknown();
        int at = text.IndexOf("://", StringComparison.Ordinal); var rest = at < 0 ? "" : text[(at + 3)..]; var scheme = SchemeOf(text);
        if (scheme == Kvn.Swap.LinkSchemes.Own) return Own(rest);
        if (ClientsRaw.Contains(scheme) || Servers.Contains(scheme)) return new Raw(text);
        return Clients.Contains(scheme) ? Client(rest) : new Unknown();
    }

    static bool Clean(string text) => !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
    static string SchemeOf(string link) { int at = link.IndexOf("://", StringComparison.Ordinal); return at <= 0 ? "" : link[..at].Trim().ToLowerInvariant(); }
    static string Before(string text, char c) { int i = text.IndexOf(c); return i < 0 ? text : text[..i]; }
    static string After(string text, char c) { int i = text.IndexOf(c); return i < 0 ? "" : text[(i + 1)..]; }

    static QuickLink Own(string rest)
    {
        var query = After(rest, '?'); var path = Before(Before(rest, '?'), '#').Trim('/');
        switch (Before(path, '/').ToLowerInvariant())
        {
            case "import" or "add": return ImportOf(query);
            case "connect": return new Connect();
            case "disconnect": return new Disconnect();
            case "toggle": return new Toggle();
            case "update": return new Update();
            case "open": var page = (Parameters(query).GetValueOrDefault("page") ?? After(path, '/')).ToLowerInvariant(); return Pages.Contains(page) ? new Open(page) : new Unknown();
            default: return new Unknown();
        }
    }

    static QuickLink ImportOf(string query)
    {
        // an address pasted into the link as it is: its own «&» belong to it, only our name at the end does not
        if (PlainAddress.Match(query) is { Success: true } m)
        {
            var whole = m.Groups[1].Value; int name = whole.LastIndexOf("&name=", StringComparison.Ordinal);
            return name < 0 ? Target(whole, null) : Target(whole[..name], Uri.UnescapeDataString(whole[(name + 6)..]));
        }
        var values = Parameters(query); return values.TryGetValue("url", out var url) ? Target(url, values.GetValueOrDefault("name")) : new Unknown();
    }

    static QuickLink Client(string rest)
    {
        var values = Parameters(After(rest, '?')); if (values.TryGetValue("url", out var url)) return Target(url, values.GetValueOrDefault("name"));
        return AddressInPath.Match(rest) is { Success: true } m ? Target(Uri.UnescapeDataString(m.Value), null) : new Unknown();
    }

    static QuickLink Target(string address, string? name)
    {
        if (!Clean(address)) return new Unknown(); var scheme = SchemeOf(address);
        if (Servers.Contains(scheme) || ClientsRaw.Contains(scheme)) return new Raw(address);
        if (scheme != "https") return new Unknown();
        var host = Before(Before(Before(address[8..], '/'), '?'), '#'); if (host.Contains('@') || !host.Contains('.')) return new Unknown();
        var title = new string((name ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim(); if (title.Length > MaxName) title = title[..MaxName];
        return new Import(address, title.Length == 0 ? null : title);
    }

    /// The first value of each parameter, decoded; a «+» stays a plus.
    static Dictionary<string, string> Parameters(string query)
    {
        var values = new Dictionary<string, string>(); foreach (var part in Before(query, '#').Split('&')) if (part.Contains('=')) values.TryAdd(Before(part, '=').ToLowerInvariant(), Uri.UnescapeDataString(After(part, '='))); return values;
    }
}
