using Kvn.Import;
namespace Kvn.Services;

public sealed record FetchResult(IReadOnlyList<ImportedNode> Nodes, IReadOnlyList<string> Warnings, int Skipped, string Title, long UsedBytes, long TotalBytes, DateTime? ExpiresAt, int UpdateHours, bool OurService)
{
    public SubscriptionMetadata? Metadata { get; init; }
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
    /// The server said "not modified": the stored servers stay as they are.
    public bool NotModified { get; init; }
    public bool ViaProxy { get; init; }
    /// How the answer came and how long the request took: `direct`, `tunnel` or `bypass` (the address through DoH with TLS in pieces); the journal says it for every fetch, so a slow subscription can be explained after the fact.
    public string Route { get; init; } = "";
    public TimeSpan Elapsed { get; init; }
}

public class SubscriptionFetchException(string message) : Exception(message)
{
    /// The server answered with this status, on the way through the VPN or past it (`Library.Tell`); null: there was no answer.
    public int? AnswerStatus { get; init; } public bool AnswerViaProxy { get; init; }
}

/// Downloads a subscription and reads it with the same importer that was proven equal to Python on the real servers and on the link corpus.
/// The request, the routes and the answers follow `importer/subscription_http.py` (see SubscriptionHttp).
public sealed class SubscriptionService(string appVersion = "0.9.0-dev")
{
    /// Marks subscriptions served by our own service (the response header of the vpnbot panel).
    public const string ServiceHeader = "zapret-vpn-service";
    readonly SubscriptionHttp _http = new(appVersion);
    public SubscriptionHttp Http => _http;

    public Task<FetchResult> FetchAsync(string url, CancellationToken ct = default) => FetchAsync(new SubscriptionRequest(url), FetchMode.Auto, 0, ct: ct);

    public async Task<FetchResult> FetchAsync(SubscriptionRequest request, FetchMode mode, int proxyPort, Action<bool>? onRoute = null, CancellationToken ct = default)
    {
        var raw = await _http.FetchAsync(request, mode, proxyPort, onRoute: onRoute, ct: ct);
        var (url, _) = SubscriptionHttp.ResolveSource(request.StoredUrl.Length > 0 ? request.StoredUrl : request.Url);
        if (raw.NotModified) return new FetchResult(Array.Empty<ImportedNode>(), Array.Empty<string>(), 0, "", 0, 0, null, 0, raw.Headers.ContainsKey(ServiceHeader)) { Headers = raw.Headers, NotModified = true, ViaProxy = raw.ViaProxy, Route = RouteOf(raw), Elapsed = raw.Elapsed };
        var parsed = Parse(raw.Data);
        var bodyText = SubscriptionPayload.BodyText(raw.Data);
        var headers = SubscriptionMetadata.MergeHeaders(raw.Headers, bodyText); var meta = SubscriptionMetadata.Parse(headers, url);
        return parsed with
        {
            Title = meta.Title, UsedBytes = meta.Used, TotalBytes = meta.Total, ExpiresAt = meta.ExpiresAt, UpdateHours = meta.ProviderIntervalHours ?? 0, OurService = headers.ContainsKey(ServiceHeader),
            Metadata = meta, Headers = raw.Headers, ViaProxy = raw.ViaProxy, Route = RouteOf(raw), Elapsed = raw.Elapsed,
        };
    }

    static string RouteOf(RawFetch raw) => raw.Route.Length > 0 ? raw.Route : raw.ViaProxy ? "tunnel" : "direct";

    /// The body alone (also used by tests with the real recorded bodies).
    public static FetchResult Parse(byte[] body)
    {
        try { var (nodes, warnings, skipped) = SubscriptionPayload.Parse(body); return new FetchResult(nodes, warnings, skipped, "", 0, 0, null, 0, false); }
        catch (SubscriptionParseException e) { throw new SubscriptionFetchException(e.Message); }
    }

    /// `upload=0; download=123; total=456; expire=1700000000`
    public static (long used, long total, DateTime? expire) ParseUserInfo(string header)
    {
        var m = SubscriptionMetadata.Parse(new Dictionary<string, string> { ["subscription-userinfo"] = header }, "");
        return (m.Used, m.Total, m.ExpiresAt);
    }
}
