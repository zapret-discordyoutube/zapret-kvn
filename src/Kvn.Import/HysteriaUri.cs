using System.Text.RegularExpressions;
namespace Kvn.Import;

/// The validity half of `classify_hysteria_uri` (engines/hysteria/runtime_contract.py): a Hysteria2 link is handed to the official client
/// as the original text, so what the client cannot take is refused at import, with the reason. Returns null for a valid link.
public static class HysteriaUri
{
    static readonly HashSet<string> TrueValues = new() { "1", "true", "yes", "on", "t" }, FalseValues = new() { "0", "false", "no", "off", "f", "" };
    static readonly HashSet<string> KnownKeys = new() { "auth", "sni", "insecure", "obfs", "obfspassword", "up", "down", "pinsha256", "ech", "hopinterval", "minpacketsize", "maxpacketsize" };
    static readonly Regex Pin = new("^[0-9a-f]{64}$", RegexOptions.Compiled), BadPercent = new("%(?![0-9A-Fa-f]{2})", RegexOptions.Compiled);

    static string CanonicalKey(string value)
    {
        var key = (value ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
        return key switch { "servername" or "peer" => "sni", "allowinsecure" or "skipcertverify" => "insecure", "upmbps" or "upbps" => "up", "downmbps" or "downbps" => "down", _ => key };
    }
    static bool Control(string s) => s.Any(c => c < 32 || c == 127);
    static bool PyInt(string s, out int v) { v = 0; var t = s.StartsWith('+') ? s[1..] : s; return t.Length > 0 && t.All(char.IsAsciiDigit) && int.TryParse(t, out v); }

    public static string? Invalid(string? raw)
    {
        var text = raw ?? "";
        if (text.Length == 0 || text.Any(c => char.IsWhiteSpace(c) || c < 32 || c == 127)) return "Hysteria2 URI contains whitespace or a control character";
        if (BadPercent.IsMatch(text)) return "Hysteria2 URI has invalid percent encoding";
        var parsed = UrlSplit.Parse(text);
        if (parsed.Netloc.Contains('[') != parsed.Netloc.Contains(']')) return "Hysteria2 URI has invalid authority";
        if (parsed.Scheme is not ("hy2" or "hysteria2")) return "unsupported Hysteria2 URI scheme";
        var host = UrlSplit.Unquote(parsed.Hostname ?? "");
        if (host.Length == 0 || Control(host)) return "Hysteria2 URI has invalid server";
        var authority = parsed.HostPort; string portUnion;
        if (authority.StartsWith('['))
        {
            int c = authority.IndexOf(']'); if (c < 0) return "Hysteria2 URI has invalid IPv6 server";
            var rest = authority[(c + 1)..]; portUnion = rest.StartsWith(':') ? rest[1..] : rest; if (portUnion.Length == 0) portUnion = "443";
        }
        else
        {
            if (authority.Count(ch => ch == ':') > 1) return "Hysteria2 URI requires brackets around IPv6 server";
            portUnion = authority.Contains(':') ? authority[(authority.LastIndexOf(':') + 1)..] : "443";
        }
        foreach (var part in portUnion.Split(','))
        {
            var bounds = part.Split('-', 2); var ports = new List<int>();
            foreach (var b in bounds) { if (!PyInt(b, out var v)) return "Hysteria2 URI has invalid port union"; ports.Add(v); }
            if (ports.Any(p => p < 1 || p > 65535) || (ports.Count == 2 && ports[0] > ports[1])) return "Hysteria2 URI has invalid port union";
        }
        var query = new Dictionary<string, string>();
        foreach (var (rawKey, value) in UrlSplit.ParseQueryPairs(parsed.Query))
        {
            var key = CanonicalKey(rawKey);
            if (Control(key + value)) return "Hysteria2 URI query contains a control character";
            if (KnownKeys.Contains(key) && query.ContainsKey(key)) return "Hysteria2 URI repeats a known query parameter";
            query[key] = value;
        }
        var netloc = parsed.Netloc; var rawAuth = netloc.Contains('@') ? netloc[..netloc.LastIndexOf('@')] : "";
        var auth = UrlSplit.Unquote(rawAuth.Length > 0 ? rawAuth : query.GetValueOrDefault("auth", ""));
        if (auth.Length == 0) return "Hysteria2 URI is missing authentication";
        if (Control(auth)) return "Hysteria2 authentication contains a control character";
        var insecureText = query.GetValueOrDefault("insecure", "").Trim().ToLowerInvariant();
        if (!TrueValues.Contains(insecureText) && !FalseValues.Contains(insecureText)) return "Hysteria2 URI has invalid insecure value";
        bool insecure = TrueValues.Contains(insecureText);
        var pin = query.GetValueOrDefault("pinsha256", "").Trim().ToLowerInvariant().Replace(":", "").Replace("-", "");
        if (pin.Length > 0 && !Pin.IsMatch(pin)) return "Hysteria2 pinSHA256 must contain exactly 32 SHA-256 bytes";
        if (insecure && pin.Length == 0) return "Hysteria2 insecure requires certificate pin";
        var obfs = query.GetValueOrDefault("obfs", "").Trim().ToLowerInvariant(); var kind = obfs is "" or "none" or "plain" ? "none" : obfs;
        if (kind is not ("none" or "salamander" or "gecko")) return $"Hysteria2 obfs '{kind}' is unsupported";
        if (kind != "none" && query.GetValueOrDefault("obfspassword", "").Length == 0) return $"invalid hysteria2 link: {kind} obfs requires obfs-password";
        return null;
    }
}
