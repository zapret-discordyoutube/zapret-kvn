using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kvn.Import;
namespace Kvn.Services;

/// What the answer says about the subscription itself (not about its servers): title, traffic, expiry, update interval, move, support pages.
public sealed record SubscriptionMetadata(string Title, int? ProviderIntervalHours, long Upload, long Download, long Total, long Expire, string WebPageUrl, string SupportUrl, string MovedPermanentlyTo)
{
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
            SafeHttpUrl(H("profile-web-page-url")), SafeHttpUrl(H("support-url")), SafeHttpUrl(H("moved-permanently-to")));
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
        if (u.Fragment.Length > 0) return UrlSplit.Unquote(u.Fragment).Trim();
        var path = u.Path.TrimEnd('/'); var basename = UrlSplit.Unquote(path[(path.LastIndexOf('/') + 1)..]);
        basename = Regex.Replace(basename, @"\.(?:txt|json|ya?ml)$", "", RegexOptions.IgnoreCase);
        return basename.Length > 0 ? basename : (u.Hostname ?? "Подписка");
    }
}
