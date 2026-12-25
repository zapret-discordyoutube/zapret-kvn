using System.Diagnostics;
namespace Kvn.Services.Updates;

/// Every route to the release host failed. The message is the one the person reads: what is wrong and what helps.
public sealed class UpdateNetworkException(IReadOnlyList<string> failures, bool vpnWasUp) : Exception(
    "Сервер выпусков недоступен из этой сети (возможно, сеть закрывает GitHub). " + (vpnWasUp ? "" : "Подключите VPN и повторите: обновление пойдёт через него. ") + "Что ответил каждый путь: " + string.Join("; ", failures));

/// The routes to the release host, one after another: straight, through the running VPN (when its local proxy port is known), and the bypass of a block by name (an address from trusted DoH and a split TLS hello,
/// the same route the subscriptions use). A network that closes the host answers a plain request with a TLS error or with silence; the next route is tried at once, and the last error lists what every route said.
public static class ReleaseRoutes
{
    // The route that worked last is tried first for half an hour: after a block was found the next request (the pack after the feed) does not wait for the direct route to fail again.
    static string _lastGood = ""; static DateTime _lastGoodAt;

    public const string Direct = "напрямую", ViaVpn = "через VPN", Bypass = "в обход блокировки";

    /// The order of the routes (owner 2026-12-02: «first through the VPN, then direct»): through the running VPN first, when it is up; then straight; the bypass of a block by name last. The route that worked last stays first
    /// for half an hour among the routes that do NOT go through the VPN, so a blocked host is not asked straight again for every file; it never pushes the VPN out of first place.
    public static IReadOnlyList<string> Order(bool vpnUp, string lastGood, TimeSpan sinceLastGood)
    {
        var rest = new List<string> { Direct, Bypass };
        if (lastGood.Length > 0 && sinceLastGood < TimeSpan.FromMinutes(30) && rest.IndexOf(lastGood) is > 0 and var at) { rest.RemoveAt(at); rest.Insert(0, lastGood); }
        return vpnUp ? new[] { ViaVpn }.Concat(rest).ToList() : rest;
    }

    public static async Task<T> RunAsync<T>(TimeSpan timeout, string userAgent, int vpnProxyPort, Func<HttpClient, Task<T>> work, Action<string> log, SubscriptionHttp? bypass = null)
    {
        bypass ??= new SubscriptionHttp(userAgent);
        HttpClient Make(HttpMessageHandler h) { var c = new HttpClient(h) { Timeout = timeout }; c.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent); return c; }
        var makers = new Dictionary<string, Func<HttpClient>>
        {
            [Direct] = () => { var straight = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) }; if (Kvn.Cores.OwnTraffic.PastTun) Kvn.Cores.OwnTraffic.GoStraight(straight); return Make(straight); },
            [ViaVpn] = () => Make(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), UseProxy = true, Proxy = new System.Net.WebProxy($"http://127.0.0.1:{vpnProxyPort}") }),
            [Bypass] = () => Make(bypass.NewBypassHandler()),
        };
        var routes = Order(vpnProxyPort > 0, _lastGood, DateTime.UtcNow - _lastGoodAt).Select(n => (Name: n, Open: makers[n])).ToList();
        var failures = new List<string>();
        foreach (var (name, open) in routes)
        {
            var clock = Stopwatch.StartNew();
            try { using var http = open(); var result = await work(http); _lastGood = name; _lastGoodAt = DateTime.UtcNow; if (failures.Count > 0) log($"update: the release host was reached {name} after: {string.Join("; ", failures)}"); return result; }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or TimeoutException)
            { var why = FetchFailure.DescribeTransport(e, clock.Elapsed.TotalSeconds); failures.Add($"{name}: {why}"); log($"update: {name} failed: {why}"); }
        }
        throw new UpdateNetworkException(failures, vpnProxyPort > 0);
    }
}
