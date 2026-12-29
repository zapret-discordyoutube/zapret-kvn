using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
namespace Kvn.Services;

public enum FetchMode { Auto, Direct, Proxy }

/// What a subscription request needs from the stored subscription (a client profile decides the headers, the cache validators make it conditional).
public sealed record SubscriptionRequest(string Url, string ClientProfile = "zapret", string UserAgent = "", bool SendHwid = false, string Hwid = "", string Etag = "", string LastModified = "", bool Force = false, bool OwnService = false)
{
    /// The link of the subscription when `Url` is one of its other names: what the answer says about a move is measured against it.
    public string StoredUrl { get; init; } = "";
}

public sealed record RawFetch(byte[] Data, IReadOnlyDictionary<string, string> Headers, int Status, bool NotModified, bool ViaProxy, TimeSpan Elapsed, string Route = "");

/// Port of `importer/subscription_http.py` without the Chromium stack: the routes (direct and through the connected VPN's HTTP port) start one
/// after the other and race, the first usable answer wins, the whole load fits the deadline whatever the network does.
public sealed class SubscriptionHttp(string appVersion)
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30), ProxyHeadStart = TimeSpan.FromSeconds(1), DirectGrace = TimeSpan.FromSeconds(3), AttemptTimeout = TimeSpan.FromSeconds(15);
    public static readonly string[] Profiles = { "zapret", "happ", "incy", "v2raytun", "custom" };
    static readonly Dictionary<string, string> ProfileAgents = new() { ["happ"] = "Happ/3.13.0", ["incy"] = "INCY/1.0/Windows", ["v2raytun"] = "v2rayTun/2.3.5" };
    static readonly Dictionary<string, string> WrappedPrefixes = new(StringComparer.OrdinalIgnoreCase) { ["happ://add/"] = "happ", ["incy://add/"] = "incy", ["incy://import/"] = "incy", ["v2raytun://import/"] = "v2raytun" };
    static readonly Regex LauncherPath = new(@"^/(happ|incy|v2raytun)(?:\.html)?/+(https?(?::|%3a).+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex PanelHwid = new("^[A-Za-z0-9=-]{10,64}$", RegexOptions.Compiled);
    static readonly string[] HwidRefusal = { "x-hwid-not-supported", "x-hwid-max-devices-reached" };

    public static string NormalizeProfile(string? value) { var p = (value ?? "").Trim().ToLowerInvariant(); return Profiles.Contains(p) ? p : "custom"; }
    public string DefaultUserAgent => "ZapretKVN/" + appVersion;
    public string ProfileUserAgent(string profile) => ProfileAgents.TryGetValue(NormalizeProfile(profile), out var ua) ? ua : DefaultUserAgent;
    public static bool IsPanelCompatibleHwid(string? value) => PanelHwid.IsMatch((value ?? "").Trim());

    // ---- the address of a subscription: plain http(s), a launcher page of a client, or an open add/import deep link ----
    public static (string Url, string? ProfileHint) ResolveSource(string? value)
    {
        var text = (value ?? "").Trim(); var u = Kvn.Import.UrlSplit.Parse(text);
        if (u.Scheme is "http" or "https" && u.Hostname is not null) return ResolveLauncherPage(u) ?? (text, null);
        if (Kvn.Import.HappCrypt.IsHappCryptLink(text)) return ResolveHappCrypt(text);
        if (u.Scheme is "happ" or "incy" or "v2raytun")
        {
            if (u.Netloc.ToLowerInvariant().Contains("crypt") || u.Path.ToLowerInvariant().TrimStart('/').StartsWith("crypt")) throw new SubscriptionFetchException("Зашифрованные ссылки Happ пока не поддерживаются этим клиентом");
            var q = Kvn.Import.UrlSplit.ParseQueryFirst(u.Query); string candidate = ""; string? hint = null;
            var fromQuery = q.TryGetValue("url", out var qu) && qu.Length > 0 ? qu : q.GetValueOrDefault("data", "");
            if (fromQuery.Length > 0) { candidate = fromQuery.Trim(); hint = u.Scheme; }
            else foreach (var (prefix, profile) in WrappedPrefixes) if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { candidate = Uri.UnescapeDataString(text[prefix.Length..]).Trim(); hint = profile; break; }
            if (candidate.Length > 0 && hint is not null)
            {
                candidate = DecodeWrappedUrl(candidate); var inner = Kvn.Import.UrlSplit.Parse(candidate);
                if (inner.Scheme is "http" or "https" && inner.Hostname is not null) return (candidate, hint);
            }
        }
        throw new SubscriptionFetchException("Ссылка подписки должна начинаться с http:// или https:// (или быть открытой ссылкой add/import Happ, INCY, v2RayTun)");
    }

    /// `happ://crypt*` -> the plain subscription URL it hides.
    static (string Url, string? ProfileHint) ResolveHappCrypt(string link)
    {
        string payload;
        try { payload = Kvn.Import.HappCrypt.Decrypt(link).Text; } catch (Kvn.Import.HappCryptException e) { throw new SubscriptionFetchException(e.Message); }
        var candidate = DecodeWrappedUrl(payload.Trim()); var inner = Kvn.Import.UrlSplit.Parse(candidate);
        if (inner.Scheme is "http" or "https" && inner.Hostname is not null) return (candidate, "happ");
        throw new SubscriptionFetchException("Расшифрованная ссылка Happ не содержит адрес подписки HTTP/HTTPS");
    }

    static (string, string)? ResolveLauncherPage(Kvn.Import.UrlSplit u)
    {
        var m = LauncherPath.Match(u.Path); if (!m.Success) return null;
        var tail = m.Groups[2].Value; if (!tail.StartsWith("http:/", StringComparison.OrdinalIgnoreCase) && !tail.StartsWith("https:/", StringComparison.OrdinalIgnoreCase)) tail = Uri.UnescapeDataString(tail);
        tail = Regex.Replace(tail, @"^(https?):/+", "$1://", RegexOptions.IgnoreCase);   // proxies and messengers glue "//" in a path
        if (u.Query.Length > 0) tail += "?" + u.Query; if (u.Fragment.Length > 0) tail += "#" + u.Fragment;
        var inner = Kvn.Import.UrlSplit.Parse(tail);
        return inner.Scheme is "http" or "https" && inner.Hostname is not null ? (tail, m.Groups[1].Value.ToLowerInvariant()) : null;
    }

    static string DecodeWrappedUrl(string value)
    {
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return value;
        var compact = string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
        if (compact.Length == 0 || !Regex.IsMatch(compact, "^[A-Za-z0-9_+/=-]+$")) return value;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String((compact + new string('=', (4 - compact.Length % 4) % 4)).Replace('-', '+').Replace('_', '/'))).Trim(); } catch (FormatException) { return value; }
    }

    /// http:// to an address on the internet: anybody on the path would read the whole server list.
    public static bool CleartextOverInternet(string url)
    {
        var u = Kvn.Import.UrlSplit.Parse(url); if (u.Scheme != "http") return false;
        var host = (u.Hostname ?? "").Trim().ToLowerInvariant(); if (host == "localhost" || host.EndsWith(".localhost")) return false;
        if (!IPAddress.TryParse(host, out var ip)) return true;
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork) { var b = ip.GetAddressBytes(); return !(b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)); }
        return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC);
    }

    static string SafeHeader(string value, string name)
    {
        var t = (value ?? "").Trim(); if (t.Length == 0 || t.Contains('\r') || t.Contains('\n')) throw new SubscriptionFetchException($"{name} содержит недопустимое значение"); return t;
    }

    static string DeviceLocale() { var n = CultureInfo.CurrentUICulture.Name; return n.Length > 0 ? n : "ru-RU"; }
    static string OsRelease() => Environment.OSVersion.Version.Build >= 22000 ? "11" : "10";

    /// The headers of a subscription request. A client imitation must equal the original, not resemble it: panels match requests by header rules,
    /// and an extra header gives a fake away like a missing one.
    public Dictionary<string, string> RequestHeaders(SubscriptionRequest r)
    {
        var profile = NormalizeProfile(r.ClientProfile);
        var ua = r.UserAgent.Trim().Length > 0 ? r.UserAgent.Trim() : ProfileUserAgent(profile);
        var headers = new Dictionary<string, string> { ["Accept-Encoding"] = "identity", ["User-Agent"] = SafeHeader(ua, "User-Agent") };
        if (profile is "incy" or "v2raytun") { headers["Accept"] = "*/*"; headers["X-App-Version"] = profile == "incy" ? "1.0" : "2.3.5"; }
        else if (profile != "happ") headers["Accept"] = "text/plain, application/json;q=0.9, */*;q=0.5";
        if (profile == "incy") { headers["X-Client"] = "INCY"; headers["X-Device-Locale"] = SafeHeader(DeviceLocale(), "X-Device-Locale"); }
        if (r.SendHwid)
        {
            var hwid = (r.Hwid ?? "").Trim();
            if (hwid.Length == 0) throw new SubscriptionFetchException("HWID не задан");
            if (hwid.Length > 128 || hwid.Any(c => c < 32 || c == 127)) throw new SubscriptionFetchException("HWID содержит недопустимые символы или слишком длинный");
            headers["X-HWID"] = hwid; headers["X-Device-OS"] = "Windows"; headers["X-Ver-OS"] = SafeHeader(OsRelease(), "X-Ver-OS"); headers["X-Device-Model"] = SafeHeader(RuntimeInformationArch(), "X-Device-Model");
            if (profile == "incy") headers["X-Device-ID"] = hwid;
            if (profile == "happ") headers["X-Device-Locale"] = SafeHeader(DeviceLocale().Split('-', '_')[0] is { Length: > 0 } s ? s : "ru", "X-Device-Locale");
        }
        return headers;
    }
    static string RuntimeInformationArch() => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch { System.Runtime.InteropServices.Architecture.X64 => "AMD64", System.Runtime.InteropServices.Architecture.Arm64 => "ARM64", var a => a.ToString() };

    /// The first answering route wins. `proxyPort` > 0 means a VPN is connected and its HTTP port can carry the request.
    /// The bypass route (owner request 2026-11-28: a subscription must open even where its site does not): the name is resolved over trusted DoH and the TLS ClientHello is split inside the server name. It starts only when neither the direct request
    /// nor the VPN has answered after `BypassHeadStart`, so a network without blocks never makes a second request. A server answer on any route ends the fetch at once.
    public static readonly TimeSpan BypassHeadStart = TimeSpan.FromSeconds(2);
    public Kvn.Cores.BootstrapDns Dns { get; set; } = new();
    /// TESTS ONLY: a test server presents its own certificate. Never set by the app.
    public System.Net.Security.RemoteCertificateValidationCallback? TestCertificateValidation { get; set; }
    /// TESTS ONLY: where a name leads (null = its connection is broken off, as a filter does). Never set by the app.
    public Func<string, IPEndPoint?>? TestRoute { get; set; }
    void LeadForTests(SocketsHttpHandler handler)
    {
        if (TestRoute is not { } route) return;
        handler.ConnectCallback = async (context, token) => { var to = route(context.DnsEndPoint.Host) ?? throw new SocketException((int)SocketError.ConnectionReset); var socket = new Socket(to.AddressFamily, SocketType.Stream, ProtocolType.Tcp); await socket.ConnectAsync(to, token); return new NetworkStream(socket, ownsSocket: true); };
    }
    /// Said when the bypass route is the one that worked (the log and the notice tell the person why the subscription opened).
    public event Action<string>? Note;

    public async Task<RawFetch> FetchAsync(SubscriptionRequest request, FetchMode mode = FetchMode.Auto, int proxyPort = 0, TimeSpan? deadline = null, Action<bool>? onRoute = null, CancellationToken ct = default)
    {
        var (url, _) = ResolveSource(request.Url); var target = Kvn.Import.UrlSplit.Parse(url);
        bool canBypass = mode is FetchMode.Auto or FetchMode.Direct && target.Scheme == "https" && !CleartextOverInternet(url) && !string.IsNullOrEmpty(target.Hostname);
        if (!canBypass) return await FetchRaceAsync(request, mode, proxyPort, deadline, onRoute, ct);
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct); var limit = deadline ?? Deadline;
        var race = FetchRaceAsync(request, mode, proxyPort, deadline, onRoute, all.Token); var bypass = BypassAsync(request, url, limit, all.Token);
        var pending = new List<Task<RawFetch>> { race, bypass }; Exception? raceError = null, bypassError = null; var clock = Stopwatch.StartNew();
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending); pending.Remove(done);
            if (done.IsCompletedSuccessfully)
            {
                var result = done.Result; all.Cancel(); foreach (var other in pending) _ = other.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                if (ReferenceEquals(done, bypass)) { Note?.Invoke("подписка открыта в обход блокировки (адрес через DoH, TLS по частям)"); return result with { Route = "bypass" }; }
                return result;
            }
            // a racer can end CANCELLED (its own deadline, or the other racer cancelled it): it has no Exception; treated as a timeout of that route, never a crash of the whole fetch (NullReferenceException on win10, 2026-12-03)
            var error = done.Exception?.GetBaseException() ?? new TimeoutException("маршрут загрузки подписки прерван по времени");
            if (ct.IsCancellationRequested) { all.Cancel(); throw error; }
            if (ReferenceEquals(done, race))
            {
                raceError = error;
                if (error is not SubscriptionUnreachableException && !done.IsCanceled) { all.Cancel(); foreach (var other in pending) _ = other.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); throw error; }   // the server answered (or refused): that is the answer
            }
            else bypassError = error;
        }
        if (raceError is SubscriptionUnreachableException unreachable)
        {
            unreachable.BypassFailure = bypassError is null ? "" : bypassError is SubscriptionFetchException sf ? sf.Message : FetchFailure.DescribeTransport(bypassError, clock.Elapsed.TotalSeconds);
            throw unreachable;
        }
        throw raceError ?? bypassError ?? new SubscriptionFetchException("подписка не загружена");
    }

    async Task<RawFetch> BypassAsync(SubscriptionRequest request, string url, TimeSpan limit, CancellationToken ct)
    {
        await Task.Delay(BypassHeadStart, ct);
        return await FetchOnceAsync(request, url, false, 0, AttemptTimeout, MaxBytes, request.Force, limit - BypassHeadStart, ct, bypass: true);
    }

    /// A small request to a door of our own service (`LinkDevices`): through the VPN first when it is up, then directly, then the bypass route; the first route that brings any HTTP answer ends it. Null = no route answered. A redirect is never followed:
    /// the credential goes only to the host it was given by.
    public async Task<(int Status, string Body, TimeSpan? RetryAfter)?> OwnServiceAsync(HttpMethod method, string url, string credential, string? json, int proxyPort, CancellationToken ct)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return null;
        foreach (var route in proxyPort > 0 ? new[] { "tunnel", "direct", "bypass" } : new[] { "direct", "bypass" })
        {
            using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5), UseProxy = route == "tunnel", Proxy = route == "tunnel" ? new WebProxy($"http://127.0.0.1:{proxyPort}") : null };
            if (route == "direct") Kvn.Cores.OwnTraffic.GoStraight(handler); else if (route == "bypass") handler.ConnectCallback = (context, token) => BypassConnectAsync(context, token);
            LeadForTests(handler);
            if (TestCertificateValidation is { } validate) handler.SslOptions.RemoteCertificateValidationCallback = validate;
            using var client = new HttpClient(handler, false) { Timeout = Timeout.InfiniteTimeSpan }; using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct); attempt.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                using var request = new HttpRequestMessage(method, url); request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
                if (credential.Length > 0) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + credential);
                if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                using var body = await reply.Content.ReadAsStreamAsync(attempt.Token); using var text = new MemoryStream(); var buffer = new byte[8192]; int n;
                while ((n = await body.ReadAsync(buffer, attempt.Token)) > 0) { text.Write(buffer, 0, n); if (text.Length > 256 * 1024) return null; }
                var after = reply.Headers.RetryAfter; return ((int)reply.StatusCode, Encoding.UTF8.GetString(text.ToArray()), after?.Delta ?? (after?.Date is { } date ? date - DateTimeOffset.UtcNow : null));
            }
            catch (Exception e) when (e is HttpRequestException or IOException or SocketException or TimeoutException or System.Security.Authentication.AuthenticationException || e is OperationCanceledException && !ct.IsCancellationRequested) { }
        }
        return null;
    }

    /// The connection of the bypass route: addresses from trusted DoH (system DNS first, then DoH at the resolvers' literal IPs), each tried in turn with the ClientHello split.
    /// A handler whose connections take the bypass route (addresses from trusted DoH, ClientHello split): the updater reaches the release host through it when the network blocks that host by its name.
    public SocketsHttpHandler NewBypassHandler() => new() { ConnectTimeout = TimeSpan.FromSeconds(10), ConnectCallback = (context, token) => BypassConnectAsync(context, token) };

    async ValueTask<Stream> BypassConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host; int port = context.DnsEndPoint.Port;
        var addresses = System.Net.IPAddress.TryParse(host, out var literal) ? new[] { literal } : (Kvn.Cores.OwnTraffic.PastTun ? await Kvn.Cores.OwnTraffic.ResolveAsync(host, ct) : (await Dns.ResolveAsync(host, TimeSpan.FromSeconds(6), ct)).Addresses.Select(System.Net.IPAddress.Parse)).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(4).ToArray();
        Exception? last = null;
        foreach (var address in addresses)
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct); connect.CancelAfter(TimeSpan.FromSeconds(6));
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { Kvn.Cores.OwnTraffic.Bind(socket); await socket.ConnectAsync(new System.Net.IPEndPoint(address, port), connect.Token); return new Kvn.Cores.ClientHelloSplit(new NetworkStream(socket, ownsSocket: true), host); }
            catch (Exception e) when (e is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { socket.Dispose(); last = e; }
        }
        throw last ?? new IOException("для имени не нашлось адреса");
    }

    async Task<RawFetch> FetchRaceAsync(SubscriptionRequest request, FetchMode mode = FetchMode.Auto, int proxyPort = 0, TimeSpan? deadline = null, Action<bool>? onRoute = null, CancellationToken ct = default)
    {
        var (url, hint) = ResolveSource(request.Url); if (hint is not null && NormalizeProfile(request.ClientProfile) == "zapret") request = request with { ClientProfile = hint };
        var target = Kvn.Import.UrlSplit.Parse(url); string host = target.Hostname ?? ""; int port = target.Port ?? (target.Scheme == "https" ? 443 : 80);
        bool cleartext = CleartextOverInternet(url); var attempts = new List<(bool Via, int Port)>();
        // through the VPN first when it is up, direct after it (owner 2026-12-03: «make the subscription loading go THROUGH THE PROXY VPN FIRST and then directly», «it's better this way, safer»; the VPN route is pinned to the
        // tunnel by `OwnFetchRoute`); the second route joins after `ProxyHeadStart` and the first usable answer wins
        if (mode is FetchMode.Auto or FetchMode.Proxy && proxyPort > 0) attempts.Add((true, proxyPort));
        if (mode is FetchMode.Auto or FetchMode.Direct && !cleartext) attempts.Add((false, 0));
        if (attempts.Count == 0) throw new SubscriptionFetchException(cleartext ? FetchFailure.CleartextDirectError : "Активный HTTP-прокси недоступен");
        bool tunnelUntried = mode == FetchMode.Auto && !attempts.Any(a => a.Via);
        bool unconditional = request.Force; var clock = Stopwatch.StartNew(); var limit = deadline ?? Deadline;
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct); var results = Channel.CreateUnbounded<(bool Via, object Outcome)>();
        var pending = new Queue<(bool Via, int Port)>(attempts); var running = new HashSet<bool>(); var routeStarted = new Dictionary<bool, TimeSpan>();
        void StartNext()
        {
            var (via, p) = pending.Dequeue(); running.Add(via); routeStarted[via] = clock.Elapsed; onRoute?.Invoke(via);
            _ = Task.Run(async () =>
            {
                object outcome;
                try { outcome = await FetchOnceAsync(request, url, via, p, AttemptTimeout, MaxBytes, unconditional, limit - clock.Elapsed, all.Token); }
                catch (Exception e) { outcome = e; }
                results.Writer.TryWrite((via, outcome));
            });
        }
        StartNext(); var nextStart = ProxyHeadStart; var failures = new List<RouteFailure>(); SubscriptionServerResponseException? held = null; var expires = limit;
        while (running.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var now = clock.Elapsed; if (now >= expires) break;
            if (pending.Count > 0 && now >= nextStart) { StartNext(); continue; }
            var wait = expires - now; if (pending.Count > 0) wait = TimeSpan.FromTicks(Math.Min(wait.Ticks, (nextStart - now).Ticks));
            (bool Via, object Outcome) item;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct)) { cts.CancelAfter(wait); try { item = await results.Reader.ReadAsync(cts.Token); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; } }
            running.Remove(item.Via);
            if (item.Outcome is RawFetch ok) { all.Cancel(); return ok with { Elapsed = clock.Elapsed }; }
            if (item.Outcome is SubscriptionServerResponseException answer)
            {
                answer.ViaProxy = item.Via;
                if (answer is SubscriptionEndedException) { all.Cancel(); throw answer; }   // the word of our own service is the same on every road
                if (item.Via && running.Contains(false)) { held = answer; expires = TimeSpan.FromTicks(Math.Min(expires.Ticks, (clock.Elapsed + DirectGrace).Ticks)); continue; }   // the direct answer outranks a refusal through the VPN's exit address
                all.Cancel(); throw new SubscriptionFetchException(FetchFailure.AnsweredMessage(answer)) { AnswerStatus = answer.Status ?? 0, AnswerViaProxy = answer.ViaProxy };
            }
            // No answer on this path (DNS, connect, TLS handshake, timeout): the only case worth retrying through the proxy.
            var waited = (clock.Elapsed - routeStarted[item.Via]).TotalSeconds; var error = (Exception)item.Outcome;
            if (error is OperationCanceledException && ct.IsCancellationRequested) throw error;
            string reason = error is SubscriptionFetchException sf ? sf.Message : error is HttpRequestException or IOException or SocketException or OperationCanceledException or TimeoutException or System.Security.Authentication.AuthenticationException ? FetchFailure.DescribeTransport(error, waited) : throw error;
            failures.Add(new RouteFailure(item.Via, reason, FetchFailure.KindOf(error)));
            if (pending.Count > 0) StartNext();
        }
        all.Cancel();
        if (held is not null) throw new SubscriptionFetchException(FetchFailure.AnsweredMessage(held)) { AnswerStatus = held.Status ?? 0, AnswerViaProxy = held.ViaProxy };
        var nowEnd = clock.Elapsed; foreach (var via in running.OrderBy(v => v)) failures.Add(new RouteFailure(via, FetchFailure.NoAnswer((nowEnd - routeStarted[via]).TotalSeconds), "timeout"));
        throw new SubscriptionUnreachableException(failures, tunnelUntried, host, port);
    }

    async Task<RawFetch> FetchOnceAsync(SubscriptionRequest request, string url, bool viaProxy, int proxyPort, TimeSpan timeout, int maxBytes, bool force, TimeSpan budget, CancellationToken ct, bool bypass = false)
    {
        var clock = Stopwatch.StartNew();
        using var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10), UseProxy = viaProxy, Proxy = viaProxy ? new WebProxy($"http://127.0.0.1:{proxyPort}") : null };
        if (bypass) handler.ConnectCallback = (context, token) => BypassConnectAsync(context, token); else if (!viaProxy) Kvn.Cores.OwnTraffic.GoStraight(handler);
        LeadForTests(handler);
        if (TestCertificateValidation is { } validate) handler.SslOptions.RemoteCertificateValidationCallback = validate;
        using var http = new HttpClient(handler, false) { Timeout = Timeout.InfiniteTimeSpan };
        var headers = RequestHeaders(request);
        if (!force && request.Etag.Length > 0) headers["If-None-Match"] = request.Etag;
        if (!force && request.LastModified.Length > 0) headers["If-Modified-Since"] = request.LastModified;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct); attempt.CancelAfter(timeout);
        var current = new Uri(url); HttpResponseMessage reply; var home = current.Host; bool ours = request.OwnService || OurLink.Of(url) is not null;
        for (int hop = 0; ; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, current); foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
            // our own service knows the program under any client profile; nobody else is told, a redirect to another host included
            if (ours && string.Equals(current.Host, home, StringComparison.OrdinalIgnoreCase)) req.Headers.TryAddWithoutValidation("X-Zapret-App", "windows/" + appVersion);
            reply = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
            if ((int)reply.StatusCode is 301 or 302 or 303 or 307 or 308 && reply.Headers.Location is { } loc)
            {
                var next = loc.IsAbsoluteUri ? loc : new Uri(current, loc); reply.Dispose();
                if (next.Scheme is not ("http" or "https")) throw new SubscriptionFetchException("Перенаправление подписки использует небезопасную схему");
                if (!viaProxy && CleartextOverInternet(next.ToString())) throw new SubscriptionFetchException(FetchFailure.CleartextDirectError);
                if (hop >= 10) throw new SubscriptionServerResponseException("Слишком много перенаправлений подписки");
                current = next; continue;
            }
            break;
        }
        using (reply)
        {
            var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in reply.Headers.Concat(reply.Content.Headers)) responseHeaders[h.Key.ToLowerInvariant()] = h.Value.FirstOrDefault() ?? "";
            int status = (int)reply.StatusCode;
            if (status == 304)
            {
                if (force || !(headers.ContainsKey("If-None-Match") || headers.ContainsKey("If-Modified-Since"))) throw new SubscriptionServerResponseException("Сервер вернул 304 без условного запроса; полное тело подписки не получено");
                return new RawFetch(Array.Empty<byte>(), responseHeaders, 304, true, viaProxy, clock.Elapsed);
            }
            if (SubscriptionEndedException.Of(status, responseHeaders) is { } ended) throw ended;
            if (status >= 400 || status < 200) throw new SubscriptionServerResponseException(FetchFailure.DescribeHttp(status, responseHeaders), status);
            if (HwidRefusal.Any(responseHeaders.ContainsKey))
                // A device-id refusal often comes as HTTP 200 with placeholder nodes (0.0.0.0:1): importing them would wipe a working server list.
                throw new SubscriptionServerResponseException(FetchFailure.DescribeHttp(status, responseHeaders), status);
            var expiresAt = clock.Elapsed + (budget > TimeSpan.Zero ? budget : TimeSpan.FromSeconds(1));
            using var ms = new MemoryStream(); await using var body = await reply.Content.ReadAsStreamAsync(attempt.Token); var buf = new byte[64 * 1024]; int n;
            while ((n = await body.ReadAsync(buf, attempt.Token)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > maxBytes) throw new SubscriptionServerResponseException($"Ответ подписки превышает {maxBytes / (1024 * 1024)} МиБ");
                if (clock.Elapsed >= expiresAt) throw new SlowTransferException();
            }
            return new RawFetch(ms.ToArray(), responseHeaders, status, false, viaProxy, clock.Elapsed);
        }
    }
}
