using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kvn.Import;
namespace Kvn.Services;

/// What the answer says about the subscription itself (not about its servers): title, traffic, expiry, update interval, move, support pages.
public sealed record SubscriptionMetadata(string Title, int? ProviderIntervalHours, long Upload, long Download, long Total, long Expire, string WebPageUrl, string SupportUrl, string MovedPermanentlyTo, string Announce = "", string FallbackUrl = "", int? Devices = null)
{
    /// All the names the subscription answers under now (`SpareNames`); null = the answer did not say.
    public IReadOnlyList<string>? SpareNames { get; init; }
    public long Used => Math.Max(0, Upload) + Math.Max(0, Download);
    public DateTime? ExpiresAt => Expire > 0 ? DateTimeOffset.FromUnixTimeSeconds(Expire).LocalDateTime : null;

    static readonly Regex CommentHeader = new(@"^\s*(?://|#)\s*([^:]+?)\s*:\s*(.*?)\s*$", RegexOptions.Compiled);

    /// Headers of the answer plus the `# key: value` comment lines at the top of the body (first ten lines), the answer's own headers winning.
    public static Dictionary<string, string> MergeHeaders(IReadOnlyDictionary<string, string> headers, string bodyText)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in headers) { var t = (v ?? "").Trim(); if (t.Length > 0) merged[k.Trim().ToLowerInvariant()] = t; }
        foreach (var line in LinkParser.SplitLines(bodyText).Take(10)) { var m = CommentHeader.Match(line); if (m.Success) merged.TryAdd(m.Groups[1].Value.Trim().ToLowerInvariant(), m.Groups[2].Value.Trim()); }
        return merged;
    }

    public static SubscriptionMetadata Parse(IReadOnlyDictionary<string, string> headers, string sourceUrl)
    {
        string H(string k) => headers.TryGetValue(k, out var v) ? v : "";
        var values = new Dictionary<string, long>();
        foreach (var part in H("subscription-userinfo").Split(';'))
        {
            var kv = part.Split('=', 2); if (kv.Length != 2 || !long.TryParse(kv[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) continue;
            values[kv[0].Trim().ToLowerInvariant()] = Math.Max(0, n);
        }
        int? interval = int.TryParse(H("profile-update-interval"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0 ? hours : null;
        return new SubscriptionMetadata(ProfileTitle(headers, sourceUrl), interval, values.GetValueOrDefault("upload"), values.GetValueOrDefault("download"), values.TryGetValue("total", out var total) ? total : values.GetValueOrDefault("totl"), values.GetValueOrDefault("expire"),
            SafeHttpUrl(H("profile-web-page-url")), SafeHttpUrl(H("support-url")), MovedTo(headers, sourceUrl), AnnounceText(H("announce")), OtherHttps(H("fallback-url"), sourceUrl), DevicesAllowed(H("zapret-devices"))) { SpareNames = Kvn.Services.SpareNames.Parse(H(Kvn.Services.SpareNames.Header)) };
    }

    /// Where the subscription moved (the Happ standard `new-url` / `new-domain`, and our older `moved-permanently-to`): an https link other than
    /// the current one, or "" (owner 2026-12-13: the app switches by itself, the old link stays as a backup).
    static string MovedTo(IReadOnlyDictionary<string, string> headers, string sourceUrl)
    {
        string H(string k) => headers.TryGetValue(k, out var v) ? v : "";
        var full = OtherHttps(H("new-url"), sourceUrl); if (full.Length > 0) return full;
        full = OtherHttps(H("moved-permanently-to"), sourceUrl); if (full.Length > 0) return full;
        var domain = H("new-domain").Trim(); if (domain.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) domain = domain[8..]; domain = domain.TrimEnd('/');
        if (domain.Length == 0 || !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var cur)) return "";
        var hostPart = domain.Split(':')[0]; int port = domain.Contains(':') && int.TryParse(domain[(domain.IndexOf(':') + 1)..], out var p) ? p : -1;
        if (hostPart.Length == 0 || !hostPart.All(c => char.IsLetterOrDigit(c) || c is '.' or '-')) return "";
        // Built as text so an already encoded path keeps its `%XX` as it is.
        var rebuilt = "https://" + (cur.UserInfo.Length > 0 ? cur.UserInfo + "@" : "") + hostPart + (port > 0 ? ":" + port : "") + cur.AbsolutePath + cur.Query;
        return OtherHttps(rebuilt, sourceUrl);
    }

    static string OtherHttps(string value, string sourceUrl)
    {
        var t = (value ?? "").Trim(); if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host.Length == 0) return "";
        return string.Equals(t.TrimEnd('/'), (sourceUrl ?? "").Split('#')[0].TrimEnd('/'), StringComparison.Ordinal) ? "" : t;
    }

    /// `zapret-devices: N` of our own service (vpnbot 2026-12-17): how many devices the tariff allows, the PC included; it caps the phones that use this PC (`PhoneShare`). Anything but an integer 1..64 is no header.
    static int? DevicesAllowed(string raw) => int.TryParse((raw ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 64 ? n : null;

    /// The provider's notice: `base64:` or plain text, one line, at most 200 characters (the limit Happ shows).
    static string AnnounceText(string raw)
    {
        var t = (raw ?? "").Trim(); if (t.Length == 0) return "";
        if (t.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
        {
            try { var enc = t[7..].Trim().Replace('-', '+').Replace('_', '/'); enc += new string('=', (4 - enc.Length % 4) % 4); t = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(enc)); }
            catch (Exception e) when (e is FormatException or DecoderFallbackException) { return ""; }
        }
        t = Regex.Replace(t, @"\s+", " ").Trim();
        return t.Length > 200 ? t[..199].TrimEnd() + "…" : t;
    }

    static string SafeHttpUrl(string value) { var t = (value ?? "").Trim(); var u = UrlSplit.Parse(t); return u.Scheme is "http" or "https" && u.Hostname is not null ? t : ""; }

    static string ProfileTitle(IReadOnlyDictionary<string, string> headers, string sourceUrl)
    {
        string H(string k) => headers.TryGetValue(k, out var v) ? v : "";
        var title = UrlSplit.Unquote(H("profile-title").Trim());
        if (title.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
        {
            try { var enc = title[(title.IndexOf(':') + 1)..].Trim(); enc += new string('=', (4 - enc.Length % 4) % 4); title = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(enc.Replace('-', '+').Replace('_', '/'))).Trim(); }
            catch (Exception e) when (e is FormatException or DecoderFallbackException) { title = ""; }
        }
        if (title.Length > 0) return title;
        var m = Regex.Match(H("content-disposition"), @"filename\*?=(?:UTF-8''|"")?([^"";]+)", RegexOptions.IgnoreCase);
        if (m.Success) { var name = Regex.Replace(UrlSplit.Unquote(m.Groups[1].Value).Trim().Trim('"'), @"\.(?:txt|json|ya?ml)$", "", RegexOptions.IgnoreCase); if (name.Length > 0) return name; }
        var u = UrlSplit.Parse(sourceUrl);
        // No name from the provider or the link: "" and the library names the subscription after its protocols (owner 2026-12-16). The last
        // part of the path was used before, which for a provider link is its token («3J3jrb4jfc»), not a name.
        return u.Fragment.Length > 0 ? UrlSplit.Unquote(u.Fragment).Trim() : "";
    }
}
