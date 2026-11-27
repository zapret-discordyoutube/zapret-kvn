using System.Globalization;
using System.Net;
using Kvn.Import;
namespace Kvn.Services;

public sealed record FetchResult(IReadOnlyList<ImportedNode> Nodes, IReadOnlyList<string> Warnings, int Skipped, string Title, long UsedBytes, long TotalBytes, DateTime? ExpiresAt, int UpdateHours, bool OurService);

public sealed class SubscriptionFetchException(string message) : Exception(message);

/// Downloads a subscription and parses it with the same importer that was proven equal to Python on the real servers.
/// Headers follow Python's default profile: its own User-Agent, identity encoding, a plain Accept; panels match on headers, so no extras.
public sealed class SubscriptionService(string appVersion = "0.9.0-dev")
{
    public const int MaxBodyBytes = 16 * 1024 * 1024;
    /// Marks subscriptions served by our own service (the response header of the vpnbot panel).
    public const string ServiceHeader = "zapret-vpn-service";

    public async Task<FetchResult> FetchAsync(string url, CancellationToken ct = default)
    {
        url = (url ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new SubscriptionFetchException("Ссылка подписки должна начинаться с http:// или https://");
        using var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = true, MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(10) };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.TryAddWithoutValidation("User-Agent", "ZapretKVN/" + appVersion); req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        req.Headers.TryAddWithoutValidation("Accept", "text/plain, application/json;q=0.9, */*;q=0.5");
        HttpResponseMessage reply;
        try { reply = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException e) { throw new SubscriptionFetchException("Не удалось скачать подписку: " + (e.InnerException?.Message ?? e.Message)); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SubscriptionFetchException("Сервер подписки не ответил за 30 секунд"); }
        using (reply)
        {
            if (reply.RequestMessage?.RequestUri?.Scheme is not ("http" or "https")) throw new SubscriptionFetchException("Перенаправление подписки использует небезопасную схему");
            if (!reply.IsSuccessStatusCode) throw new SubscriptionFetchException($"Сервер подписки ответил HTTP {(int)reply.StatusCode}");
            using var ms = new MemoryStream(); await using var body = await reply.Content.ReadAsStreamAsync(ct); var buf = new byte[81920]; int n;
            while ((n = await body.ReadAsync(buf, ct)) > 0) { ms.Write(buf, 0, n); if (ms.Length > MaxBodyBytes) throw new SubscriptionFetchException("Подписка слишком большая"); }
            var parsed = Parse(ms.ToArray());
            string H(string name) => reply.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() ?? "" : "";
            var info = ParseUserInfo(H("subscription-userinfo"));
            int.TryParse(H("profile-update-interval"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours);
            var title = Uri.UnescapeDataString(H("profile-title").Trim());
            return parsed with { Title = title, UsedBytes = info.used, TotalBytes = info.total, ExpiresAt = info.expire, UpdateHours = hours, OurService = H(ServiceHeader).Length > 0 };
        }
    }

    /// The body alone (also used by tests with the real recorded bodies).
    public static FetchResult Parse(byte[] body)
    {
        try { var (nodes, warnings, skipped) = SubscriptionPayload.Parse(body); return new FetchResult(nodes, warnings, skipped, "", 0, 0, null, 0, false); }
        catch (SubscriptionParseException e) { throw new SubscriptionFetchException(e.Message); }
    }

    /// `upload=0; download=123; total=456; expire=1700000000`
    public static (long used, long total, DateTime? expire) ParseUserInfo(string header)
    {
        long up = 0, down = 0, total = 0, expire = 0;
        foreach (var part in header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2); if (kv.Length != 2 || !long.TryParse(kv[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) continue;
            switch (kv[0].Trim().ToLowerInvariant()) { case "upload": up = v; break; case "download": down = v; break; case "total": total = v; break; case "expire": expire = v; break; }
        }
        return (up + down, total, expire > 0 ? DateTimeOffset.FromUnixTimeSeconds(expire).LocalDateTime : null);
    }
}
