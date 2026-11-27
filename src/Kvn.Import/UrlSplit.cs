using System.Text;
namespace Kvn.Import;

/// Python `urllib.parse.urlsplit` semantics for the parts the importer reads (scheme, netloc, query, fragment, hostname, port,
/// username, password), so that links are read exactly as the Python importer reads them.
public sealed class UrlSplit
{
    public string Scheme { get; }
    public string Netloc { get; }
    public string Path { get; }
    public string Query { get; }
    public string Fragment { get; }
    UrlSplit(string scheme, string netloc, string path, string query, string fragment) { Scheme = scheme; Netloc = netloc; Path = path; Query = query; Fragment = fragment; }

    public static UrlSplit Parse(string url)
    {
        url = url.Replace("\t", "").Replace("\r", "").Replace("\n", "");
        string rest = url, scheme = "";
        int colon = url.IndexOf(':');
        if (colon > 0 && char.IsAsciiLetter(url[0]) && url[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')) { scheme = url[..colon].ToLowerInvariant(); rest = url[(colon + 1)..]; }
        string netloc = "";
        if (rest.StartsWith("//", StringComparison.Ordinal)) { int end = rest.IndexOfAny(new[] { '/', '?', '#' }, 2); if (end < 0) end = rest.Length; netloc = rest[2..end]; rest = rest[end..]; }
        string fragment = ""; int h = rest.IndexOf('#'); if (h >= 0) { fragment = rest[(h + 1)..]; rest = rest[..h]; }
        string query = ""; int q = rest.IndexOf('?'); if (q >= 0) { query = rest[(q + 1)..]; rest = rest[..q]; }
        return new UrlSplit(scheme, netloc, rest, query, fragment);
    }

    string? UserInfo => Netloc.Contains('@') ? Netloc[..Netloc.LastIndexOf('@')] : null;
    public string HostPort => Netloc[(Netloc.LastIndexOf('@') + 1)..];
    public string? Username => UserInfo is { } u ? u.Split(':', 2)[0] : null;
    public string? Password => UserInfo is { } u && u.Contains(':') ? u[(u.IndexOf(':') + 1)..] : null;

    public string? Hostname
    {
        get
        {
            var hp = HostPort; string host;
            if (hp.StartsWith('[')) { int c = hp.IndexOf(']'); host = c < 0 ? hp[1..] : hp[1..c]; }
            else { int c = hp.IndexOf(':'); host = c < 0 ? hp : hp[..c]; }
            return host.Length == 0 ? null : host.ToLowerInvariant();
        }
    }

    /// Python raises ValueError for a port that is not a number or outside 0..65535; we throw the same way.
    public int? Port
    {
        get
        {
            var hp = HostPort; string? port;
            if (hp.StartsWith('[')) { int c = hp.IndexOf(']'); var suffix = c < 0 ? "" : hp[(c + 1)..]; port = suffix.StartsWith(':') ? suffix[1..] : null; }
            else { int c = hp.IndexOf(':'); port = c < 0 ? null : hp[(c + 1)..]; }
            if (port == null) return null;
            if (port.Length == 0 || !port.All(char.IsAsciiDigit)) throw new FormatException("Port could not be cast to integer value");
            int v = int.Parse(port); if (v > 65535) throw new FormatException("Port out of range 0-65535"); return v;
        }
    }

    /// `parse_qsl(query, keep_blank_values=True)`: ordered pairs, duplicates kept.
    public static List<(string Key, string Value)> ParseQueryPairs(string query)
    {
        var l = new List<(string, string)>();
        foreach (var pair in query.Split('&')) { if (pair.Length == 0) continue; int eq = pair.IndexOf('='); l.Add((UnquotePlus(eq < 0 ? pair : pair[..eq]), eq < 0 ? "" : UnquotePlus(pair[(eq + 1)..]))); }
        return l;
    }

    public UrlSplit With(string? netloc = null, string? query = null) => new(Scheme, netloc ?? Netloc, Path, query ?? Query, Fragment);

    /// `urlunsplit` / `geturl()`.
    public string Geturl()
    {
        var url = Path;
        if (Netloc.Length > 0) { if (url.Length > 0 && url[0] != '/') url = "/" + url; url = "//" + Netloc + url; }
        if (Scheme.Length > 0) url = Scheme + ":" + url;
        if (Query.Length > 0) url += "?" + Query;
        if (Fragment.Length > 0) url += "#" + Fragment;
        return url;
    }

    public static string Unquote(string s) { try { return Uri.UnescapeDataString(s); } catch { return s; } }
    public static string UnquotePlus(string s) => Unquote(s.Replace('+', ' '));

    /// `parse_qs(query, keep_blank_values=True)` reduced to the first value of every key, in order of appearance.
    public static Dictionary<string, string> ParseQueryFirst(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&'))
        {
            if (pair.Length == 0) continue; int eq = pair.IndexOf('=');
            var k = UnquotePlus(eq < 0 ? pair : pair[..eq]); var v = eq < 0 ? "" : UnquotePlus(pair[(eq + 1)..]);
            d.TryAdd(k, v);
        }
        return d;
    }

    /// Port of `_get_param`: exact key, then case-insensitive key; a non-empty value wins over an empty one.
    public static string GetParam(Dictionary<string, string> p, string[] keys, string dflt = "")
    {
        string? empty = null;
        foreach (var k in keys) if (p.TryGetValue(k, out var v)) { if (v.Length > 0) return v; empty ??= v; }
        var lower = new Dictionary<string, string>(); foreach (var (k, v) in p) lower.TryAdd(k.ToLowerInvariant(), v);
        foreach (var k in keys) if (lower.TryGetValue(k.ToLowerInvariant(), out var v)) { if (v.Length > 0) return v; empty ??= v; }
        return empty ?? dflt;
    }
}
