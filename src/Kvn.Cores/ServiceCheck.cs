using System.Diagnostics;
using System.Net;
namespace Kvn.Cores;

public sealed record GeoRule(string Host, string Path, IReadOnlySet<int> Statuses, string Marker);
public sealed record ServiceSpec(string Key, string Title, IReadOnlyList<(string Host, string Path)> Endpoints, IReadOnlyList<GeoRule>? Geo = null);
public sealed record ServiceVerdict(string Key, string Code, string Text = "", double TtfbMedianMs = 0, double TtfbMaxMs = 0);
/// The outcome of a series of requests to one name: the time to the first byte of every request that succeeded, and the failure if there was one.
public sealed record EndpointRun(string Host, IReadOnlyList<double>? TtfbMs = null, bool Failed = false, string Reason = "") { public IReadOnlyList<double> Times => TtfbMs ?? Array.Empty<double>(); }
/// The outcome of a region request: `Blocked` = the service answered "not from your country"; `Failed` = it could not be found out.
public sealed record GeoRun(string Host, bool Blocked = false, int Status = 0, bool Failed = false, string Reason = "");

/// What opens through a server: a series of short requests to every known service over one proxy, judged by the time to the first byte (port of `network/service_check.py`). Collecting (the requests) and judging (`Judge`) are separate:
/// the verdict is proven without a network. `ok` fast answers; `slow` an ordinary request waits over 2.5 s; `pause` one or two requests waited seconds while the rest answered in fractions of a second (that is how a video freezes);
/// `partial` not every name of the service opens; `blocked` none opens; `region` the names open but the service itself refuses the country of the server (Gemini answers "user location is not supported").
public static class ServiceCheck
{
    public const string Ok = "ok", Slow = "slow", Pause = "pause", Partial = "partial", Blocked = "blocked", Region = "region", Unknown = "unknown";
    public const int RequestsPerEndpoint = 5, Parallel = 6;
    public const double ConnectTimeoutSec = 6.0, ReadTimeoutSec = 6.0, PauseMs = 2500.0, PauseRatio = 20.0, SlowMedianMs = 2500.0;
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";

    public static readonly ServiceSpec[] Services =
    {
        new("youtube", "YouTube", new[] { ("www.youtube.com", "/generate_204"), ("i.ytimg.com", "/generate_204") }),
        new("discord", "Discord", new[] { ("discord.com", "/"), ("gateway.discord.gg", "/"), ("cdn.discordapp.com", "/") }),
        new("telegram", "Telegram", new[] { ("telegram.org", "/"), ("web.telegram.org", "/") }),
        new("instagram", "Instagram", new[] { ("www.instagram.com", "/") }),
        new("facebook", "Facebook", new[] { ("www.facebook.com", "/") }),
        new("x", "X", new[] { ("x.com", "/") }),
        new("whatsapp", "WhatsApp", new[] { ("web.whatsapp.com", "/") }),
        new("spotify", "Spotify", new[] { ("www.spotify.com", "/") }),
        new("chatgpt", "ChatGPT", new[] { ("chatgpt.com", "/") }),
        // Without a key the API answers 403 where the region is supported, and 400 "user location is not supported" where it is not.
        new("gemini", "Gemini", new[] { ("gemini.google.com", "/") }, new[] { new GeoRule("generativelanguage.googleapis.com", "/v1beta/models", new HashSet<int> { 400, 403, 451 }, "user location is not supported") }),
        new("twitch", "Twitch", new[] { ("www.twitch.tv", "/") }),
        new("linkedin", "LinkedIn", new[] { ("www.linkedin.com", "/") }),
    };

    static double Median(List<double> values) { var s = values.OrderBy(v => v).ToList(); int n = s.Count; return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2.0; }

    /// The verdict of a service from the series of all its names. Makes no new request.
    public static ServiceVerdict Judge(ServiceSpec spec, IReadOnlyList<EndpointRun> runs, IReadOnlyList<GeoRun>? geoRuns = null)
    {
        if (runs.Count == 0) return new(spec.Key, Unknown, "не проверялся");
        var opened = runs.Where(r => r.Times.Count > 0).ToList();
        if (opened.Count == 0) { var reason = runs.Select(r => r.Reason).FirstOrDefault(x => x.Length > 0) ?? ""; return new(spec.Key, Blocked, $"не открывается через этот узел{(reason.Length > 0 ? $" ({reason})" : "")}"); }
        var closed = runs.Where(r => r.Times.Count == 0).Select(r => r.Host).ToList();
        var all = opened.SelectMany(r => r.Times).ToList(); double median = Median(all), worst = all.Max();
        // A block by region is more exact than any estimate of speed: the service answers but does not let the country of the server in.
        if (geoRuns?.FirstOrDefault(g => g.Blocked) is { } region) return new(spec.Key, Region, $"сервис не работает из страны этого узла (ответ {region.Status} от {region.Host}); нужен узел в другой стране", median, worst);
        if (closed.Count > 0) return new(spec.Key, Partial, $"не открылось: {string.Join(", ", closed)}", median, worst);
        if (all.Count >= 3 && worst >= PauseMs && worst >= PauseRatio * Math.Max(median, 1.0) && median < 1200)
            return new(spec.Key, Pause, $"ответы идут с паузами: обычно {Kvn.Domain.PyNumber.Fixed(median, 0)} мс, но один ждал {Kvn.Domain.PyNumber.Fixed(worst / 1000, 1)} с", median, worst);
        if (median >= SlowMedianMs) return new(spec.Key, Slow, $"отвечает медленно: обычно {Kvn.Domain.PyNumber.Fixed(median / 1000, 1)} с до первого байта", median, worst);
        return new(spec.Key, Ok, $"ответы быстрые: обычно {Kvn.Domain.PyNumber.Fixed(median, 0)} мс", median, worst);
    }

    /// One line for the card of a server: a mark and the name of every service, problems in words.
    public static string SummaryText(IEnumerable<(string Key, string Code)> verdicts)
    {
        var marks = new Dictionary<string, string> { [Ok] = "✓", [Slow] = "⚠", [Pause] = "⚠", [Partial] = "⚠", [Blocked] = "✗", [Region] = "✗", [Unknown] = "?" }; var titles = Services.ToDictionary(s => s.Key, s => s.Title);
        return string.Join("  ", verdicts.Select(v => $"{marks.GetValueOrDefault(v.Code, "?")} {titles.GetValueOrDefault(v.Key, v.Key)}"));
    }

    static HttpClient Client(int proxyPort) => new(new SocketsHttpHandler { Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}"), UseProxy = true, ConnectTimeout = TimeSpan.FromSeconds(ConnectTimeoutSec), PooledConnectionLifetime = TimeSpan.FromMinutes(1) }) { Timeout = TimeSpan.FromSeconds(ReadTimeoutSec + ConnectTimeoutSec) };

    /// A series of requests over ONE connection through the proxy. The time runs from sending the request to the headers of the answer; the first request (with the connect and the handshake) is not in the estimate of the pauses.
    public static async Task<EndpointRun> ProbeEndpointAsync(int proxyPort, string host, string path, CancellationToken ct = default)
    {
        var times = new List<double>(); using var http = Client(proxyPort);
        for (int number = 0; number < RequestsPerEndpoint; number++)
        {
            if (ct.IsCancellationRequested) break;
            var clock = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}{path}") { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent); request.Headers.TryAddWithoutValidation("Accept", "*/*");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); double ms = clock.Elapsed.TotalMilliseconds;
                var buffer = new byte[8192]; await using var stream = await response.Content.ReadAsStreamAsync(ct); await stream.ReadAsync(buffer, ct);
                times.Add(ms); if (response.Headers.ConnectionClose == true && number == 0) break;   // a service that closes after the answer will not continue the series: one measure is enough
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                var reason = (e.InnerException ?? e).GetType().Name;
                if (times.Count == 0) return new EndpointRun(host, Failed: true, Reason: reason);
                return new EndpointRun(host, times.Count > 1 ? times.Skip(1).ToList() : times, true, reason);   // the connection broke in the middle of the series: what was done is what there is
            }
        }
        return new EndpointRun(host, times.Count > 1 ? times.Skip(1).ToList() : times);
    }

    public static async Task<GeoRun> ProbeGeoAsync(int proxyPort, GeoRule rule, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return new GeoRun(rule.Host, Failed: true, Reason: "cancelled");
        try
        {
            using var http = Client(proxyPort); using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{rule.Host}{rule.Path}"); request.Headers.TryAddWithoutValidation("User-Agent", UserAgent); request.Headers.TryAddWithoutValidation("Accept", "*/*");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); int status = (int)response.StatusCode;
            var buffer = new byte[8192]; await using var stream = await response.Content.ReadAsStreamAsync(ct); int n = await stream.ReadAsync(buffer, ct); var text = System.Text.Encoding.UTF8.GetString(buffer, 0, n).ToLowerInvariant();
            return new GeoRun(rule.Host, Blocked: rule.Statuses.Contains(status) && text.Contains(rule.Marker), Status: status);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested) { return new GeoRun(rule.Host, Failed: true, Reason: (e.InnerException ?? e).GetType().Name); }
    }

    public static async Task<ServiceVerdict> CheckServiceAsync(int proxyPort, ServiceSpec spec, CancellationToken ct = default)
    {
        var runs = new List<EndpointRun>(); foreach (var (host, path) in spec.Endpoints) runs.Add(await ProbeEndpointAsync(proxyPort, host, path, ct));
        // The region is asked only when the names of the service opened: otherwise the cause is the server, not the country.
        var geo = new List<GeoRun>(); if (spec.Geo is { Count: > 0 } && runs.Any(r => r.Times.Count > 0)) foreach (var rule in spec.Geo) geo.Add(await ProbeGeoAsync(proxyPort, rule, ct));
        return Judge(spec, runs, geo);
    }

    /// All services of the catalog through one running proxy, `Parallel` at a time.
    public static async Task<Dictionary<string, ServiceVerdict>> CheckAllAsync(int proxyPort, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(Parallel);
        var tasks = Services.Select(async spec => { await gate.WaitAsync(ct); try { return await CheckServiceAsync(proxyPort, spec, ct); } finally { gate.Release(); } }).ToList();
        var all = await Task.WhenAll(tasks); return all.ToDictionary(v => v.Key);
    }
}
