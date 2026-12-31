namespace Kvn.Cores;

/// The sites that are asked whether a line works (owner 2026-12-31: «Оно проверяет связь через адрес Cloudflare. а надо через несколько запасные»). Four owners that have nothing to do with each other and with us; any answer of theirs
/// proves the line, also a refusal or an outage page (`ConnectionSession.LineStatus`). Asked over plain http inside the tunnel (`Asked`): a check comes every few seconds, and the handshakes of https alone were more traffic than a silent line, `QuietMoment` never came. The service may send another list as data (`zapret-check-sites` of the subscription), so a spoilt site is replaced without a new version. The same rules as Android `CheckSites`.
public static class CheckSites
{
    public const string Header = "zapret-check-sites"; public const int Most = 6, Least = 3, MaxLength = 600;
    /// All four answered through 8 of our exits on 2026-12-31. Not here: Microsoft (its https certificate is another name's), a second address of Google (the same owner).
    public static readonly IReadOnlyList<string> BuiltIn = new[] { "https://cp.cloudflare.com/generate_204", "https://www.gstatic.com/generate_204", "https://captive.apple.com/hotspot-detect.html", "https://connectivity-check.ubuntu.com/" };
    static volatile IReadOnlyList<string> _now = BuiltIn;
    public static IReadOnlyList<string> Now => _now;
    /// The addresses as they are asked.
    public static IReadOnlyList<string> Asked => _now.Select(s => "http" + s[5..]).ToList();

    /// The list of the header; the built-in one when it is absent, spoilt or too short to be independent.
    public static IReadOnlyList<string> Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength) return BuiltIn; var found = new List<string>(); var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Uri.TryCreate(part, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') && hosts.Add(uri.Host)) found.Add(uri.AbsoluteUri);
        return found.Count < Least ? BuiltIn : found.Take(Most).ToList();
    }
    public static void Use(string? header) => _now = Parse(header);
}
