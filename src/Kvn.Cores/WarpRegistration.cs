using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Runtime;
namespace Kvn.Cores;

/// Where a registration attempt ended: the route that worked (or the last one tried) and a short reason without addresses or secrets.
public sealed record WarpOutcome(bool Ok, string Route, string Detail, int ElapsedMs = 0);

/// Port of `network/warp_registration.py` (owner decision 2026-11-25): the app registers the WARP account itself, so the core never has to call the API
/// that some providers reset. Routes in order: the plain request; the same with the TLS ClientHello cut into small TCP segments inside the server name (a censor
/// that matches the name in the first segment does not see it); both for every other address of the API host; through the VPN already up (the last resort,
/// that connection shows the VPN server's address to the provider once). Only the file the core expects is written; nothing is logged but the route and the outcome.
public static class WarpApi
{
    public const string Host = "api.cloudflareclient.com", Path = "/v0a4471/reg"; public const int Port = 443, MaxResponse = 64 * 1024, SplitIntoName = 3;
    public static readonly string[] KnownAddresses = { "104.19.192.1", "162.159.137.105", "104.19.193.1", "162.159.138.105", "8.6.112.0", "8.47.69.0" };

    /// The routes in the order they are tried: (name, address or null for the system's, ClientHello cut).
    public static List<(string Name, string? Address, bool Fragmented)> Routes(IEnumerable<string>? found)
    {
        var targets = new List<string?> { null };
        foreach (var a in (found ?? Array.Empty<string>()).Concat(KnownAddresses)) if (!targets.Contains(a)) targets.Add(a);
        var routes = new List<(string, string?, bool)>();
        for (int i = 0; i < targets.Count; i++) { var label = i == 0 ? "api" : $"api-{i}"; foreach (var cut in new[] { false, true }) routes.Add(($"{label}{(cut ? "-fragmented" : "")}", targets[i], cut)); }
        return routes;
    }

    /// Where inside the ClientHello the first segment ends: a few bytes into the server name; the middle of the record when the name is not found.
    public static int NameOffset(ReadOnlySpan<byte> clientHello)
    {
        var at = clientHello.IndexOf(Encoding.ASCII.GetBytes(Host)); return at > 0 ? at + SplitIntoName : Math.Max(1, clientHello.Length / 2);
    }

    /// The first write of the TLS stream is the ClientHello: it goes out as two TCP segments, cut inside the server name.
    sealed class SplitFirstWrite(Stream inner) : Stream
    {
        bool _first = true;
        public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => inner.CanWrite; public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush(); public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (!_first || buffer.Length < 2) { await inner.WriteAsync(buffer, ct); return; }
            _first = false; var cut = NameOffset(buffer.Span);
            await inner.WriteAsync(buffer[..cut], ct); await inner.FlushAsync(ct); await Task.Delay(50, ct);   // a separate TCP segment, not merged by the stack
            await inner.WriteAsync(buffer[cut..], ct);
        }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    static HttpRequestMessage Request(HttpMethod method, string path, byte[] body, string? token)
    {
        var request = new HttpRequestMessage(method, $"https://{Host}{path}") { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        request.Headers.TryAddWithoutValidation("User-Agent", "WARP for Android"); request.Headers.TryAddWithoutValidation("CF-Client-Version", "a-6.35-4471");
        if (token is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Content = new ByteArrayContent(body); request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=UTF-8"); request.Headers.ConnectionClose = true;
        return request;
    }

    static async Task<byte[]> ReadBody(HttpResponseMessage response, CancellationToken ct)
    {
        if ((int)response.StatusCode != 200)
        {
            // what the API says about a refusal (an error text, never a secret) helps to tell a rate limit from a malformed request
            string reason = ""; try { var text = await response.Content.ReadAsStringAsync(ct); reason = " " + new string(text.Take(200).Where(c => c >= ' ').ToArray()); } catch (Exception e) when (e is HttpRequestException or IOException) { }
            throw new InvalidOperationException($"API answered {(int)response.StatusCode}{reason}");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct); var buffer = new MemoryStream(); var chunk = new byte[4096]; int n;
        while (buffer.Length <= MaxResponse && (n = await stream.ReadAsync(chunk, ct)) > 0) buffer.Write(chunk, 0, n);
        return buffer.ToArray();
    }

    /// One HTTPS request to the API at `address` (null: let the system resolve the host), the ClientHello optionally cut; returns the body of the 200 answer. The registration is a
    /// POST to `/reg`, the MASQUE key a PATCH to `/reg/<id>` with the device's token. `timeout` bounds the connect, and twice that the whole exchange.
    public static Task<byte[]> ExchangeAsync(string? address, byte[] body, bool fragmented, TimeSpan timeout, string method = "POST", string path = Path, string? token = null, CancellationToken ct = default)
        => ExchangeAsync(address, Port, body, fragmented, timeout, method, path, token, ct);

    /// Same, at another port (a test listens on loopback and records how the ClientHello arrives).
    public static async Task<byte[]> ExchangeAsync(string? address, int port, byte[] body, bool fragmented, TimeSpan timeout, string method = "POST", string path = Path, string? token = null, CancellationToken ct = default)
    {
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct); all.CancelAfter(timeout * 2);
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = async (context, token2) =>
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(token2); connect.CancelAfter(timeout);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    if (address is null) await socket.ConnectAsync(Host, port, connect.Token); else await socket.ConnectAsync(IPAddress.Parse(address), port, connect.Token);
                    Stream stream = new NetworkStream(socket, ownsSocket: true); return fragmented ? new SplitFirstWrite(stream) : stream;
                }
                catch { socket.Dispose(); throw; }
            },
        };
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var response = await client.SendAsync(Request(new HttpMethod(method), path, body, token), HttpCompletionOption.ResponseHeadersRead, all.Token);
        return await ReadBody(response, all.Token);
    }

    /// The same request through a proxy that is already up (the VPN): the last resort.
    public static async Task<byte[]> ThroughProxyAsync(byte[] body, string proxyUrl, TimeSpan timeout, string method = "POST", string path = Path, string? token = null, CancellationToken ct = default)
    {
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct); all.CancelAfter(timeout * 2);
        using var handler = new SocketsHttpHandler { Proxy = new WebProxy(proxyUrl), UseProxy = true, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero };
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var response = await client.SendAsync(Request(new HttpMethod(method), path, body, token), HttpCompletionOption.ResponseHeadersRead, all.Token);
        return await ReadBody(response, all.Token);
    }

    /// Python's `json.dumps(..., separators=(",", ":"))`: the `+` of the time zone stays as it is (the default encoder writes it as \\u002B).
    public static readonly JsonSerializerOptions CompactText = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string Short(Exception error) { var text = $"{error.GetType().Name}: {error.Message}"; return text.Length > 300 ? text[..300] : text; }

    /// The body of the registration: a throwaway device with the new WireGuard public key.
    public static byte[] RegistrationBody(string publicKey, DateTime? now = null, string? serial = null)
        => Encoding.UTF8.GetBytes(new JsonObject
        {
            ["key"] = publicKey, ["install_id"] = "", ["fcm_token"] = "", ["tos"] = (now ?? DateTime.UtcNow).ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + ".000+00:00", ["model"] = "PC",
            ["serial_number"] = serial ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(), ["os_version"] = "", ["key_type"] = "curve25519", ["tunnel_type"] = "wireguard", ["locale"] = "en-US",
        }.ToJsonString(CompactText));
}

public delegate Task<byte[]> WarpRequester(string? address, byte[] body, bool fragmented, TimeSpan limit, string method, string path, string? token, CancellationToken ct);

public static class WarpRegistration
{
    /// Make sure the account file exists, registering a new account over the routes. `proxyUrl` set means "through that proxy only". `budget` is the most this call may take in all.
    public static async Task<WarpOutcome> EnsureAccountAsync(string path, Func<IEnumerable<string>>? addresses = null, string? proxyUrl = null, TimeSpan? timeout = null, TimeSpan? budget = null, WarpRequester? requester = null, CancellationToken ct = default)
    {
        if (WarpDelivery.AccountFileReady(path)) return new(true, "cached", "account file is there");
        var limit = timeout ?? TimeSpan.FromSeconds(8); var total = budget ?? TimeSpan.FromSeconds(30); var clock = System.Diagnostics.Stopwatch.StartNew();
        var privateKey = X25519.NewPrivateKey(); var body = WarpApi.RegistrationBody(Convert.ToBase64String(X25519.PublicKey(privateKey)));
        var routes = proxyUrl is { Length: > 0 } ? new List<(string, string?, bool)> { ("vpn", null, false) } : WarpApi.Routes(Found(addresses));
        var last = new WarpOutcome(false, "none", "no route tried");
        foreach (var (name, address, fragmented) in routes)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = total - clock.Elapsed; if (remaining < TimeSpan.FromSeconds(2)) { last = new(false, name, $"time budget of {total.TotalSeconds:g} s is used up"); break; }
            try
            {
                var each = limit < remaining / 2 ? limit : remaining / 2;   // a route may need two timeouts (connect, then the whole exchange): never more than what is left
                var raw = proxyUrl is { Length: > 0 } ? await WarpApi.ThroughProxyAsync(body, proxyUrl, each, ct: ct) : await (requester ?? WarpApi.ExchangeAsync)(address, body, fragmented, each, "POST", WarpApi.Path, null, ct);
                WriteAccount(path, Convert.ToBase64String(privateKey), raw); return new(true, name, "registered", (int)clock.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { last = new(false, name, WarpApi.Short(e)); }
        }
        return last with { ElapsedMs = (int)clock.ElapsedMilliseconds };
    }

    internal static IEnumerable<string> Found(Func<IEnumerable<string>>? addresses) { try { return addresses?.Invoke().ToList() ?? new List<string>(); } catch (Exception) { return new List<string>(); } }

    static void WriteAccount(string path, string privateKey, byte[] raw)
    {
        var config = (JsonNode.Parse(Encoding.UTF8.GetString(raw)) as JsonObject)?["config"] as JsonObject; var iface = config?["interface"] as JsonObject; var peers = config?["peers"] as JsonArray;
        if (iface?["addresses"] is not JsonObject addresses || !Kvn.Import.LinkParser.Truthy(addresses["v4"]) || peers is null || peers.Count == 0) throw new InvalidDataException("the answer holds no account");
        WarpDelivery.Write(path, new JsonObject { ["private_key"] = privateKey, ["interface"] = iface.DeepClone(), ["peers"] = peers.DeepClone() });
    }
}

/// Port of `network/warp_masque_account.py` (owner 2026-11-26): the second account of the WARP entry, for the MASQUE tunnel the core falls back to where WireGuard is cut.
/// Two requests: the device (POST, a throwaway WireGuard key; the answer holds the id and the token) and the MASQUE key (PATCH `/reg/<id>`, the device's token); the answer is
/// kept in `<account file>.masque` in the format the core reads. After a failure the routes are skipped for ten minutes: the core copes with its own request and the connect must not wait.
public static class WarpMasqueAccount
{
    public const string KeyType = "secp256r1", TunnelType = "masque", DefaultH2V4 = "162.159.198.2"; public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(600);
    static DateTime _failedAt = DateTime.MinValue;
    public static void ForgetFailure() => _failedAt = DateTime.MinValue;

    /// A P-256 key pair: the private half as SEC1 DER (Go's `x509.ParseECPrivateKey`), the public as X.509 SPKI DER.
    public static (byte[] Private, byte[] Public) NewKey() { using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); return (key.ExportECPrivateKey(), key.ExportSubjectPublicKeyInfo()); }

    /// `162.159.198.2:0` -> `162.159.198.2`, `[2606:4700::1]:0` -> `2606:4700::1`.
    public static string HostOf(string? endpoint)
    {
        var text = (endpoint ?? "").Trim(); if (text.Length == 0) return "";
        if (text.StartsWith('[')) { var rest = text[1..]; var i = rest.IndexOf(']'); return i < 0 ? rest : rest[..i]; }
        return text.Count(c => c == ':') == 1 ? text[..text.IndexOf(':')] : text;
    }

    public static void WriteAccount(string path, byte[] privateSec1, string deviceId, string token, JsonObject profile)
    {
        var config = profile["config"] as JsonObject; var peers = config?["peers"] as JsonArray;
        if (peers is null || peers.Count == 0 || peers[0] is not JsonObject peer) throw new InvalidDataException("the answer holds no peer");
        var endpoint = peer["endpoint"] as JsonObject; var addresses = (config!["interface"] as JsonObject)?["addresses"] as JsonObject;
        if (!Kvn.Import.LinkParser.Truthy(peer["public_key"]) || addresses is null || !Kvn.Import.LinkParser.Truthy(addresses["v4"])) throw new InvalidDataException("the answer holds no MASQUE account");
        string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        WarpDelivery.Write(path, new JsonObject
        {
            ["private_key"] = Convert.ToBase64String(privateSec1), ["endpoint_v4"] = HostOf(Text(endpoint?["v4"])), ["endpoint_v6"] = HostOf(Text(endpoint?["v6"])), ["endpoint_h2_v4"] = DefaultH2V4, ["endpoint_h2_v6"] = "",
            ["endpoint_pub_key"] = peer["public_key"]!.DeepClone(), ["license"] = Text((profile["account"] as JsonObject)?["license"]), ["id"] = deviceId, ["access_token"] = token,
            ["ipv4"] = addresses["v4"]!.DeepClone(), ["ipv6"] = Text(addresses["v6"]),
        });
    }

    public static async Task<WarpOutcome> EnsureAsync(string wireguardAccount, Func<IEnumerable<string>>? addresses = null, TimeSpan? timeout = null, TimeSpan? budget = null, WarpRequester? requester = null, string? proxyUrl = null, CancellationToken ct = default)
    {
        var target = WarpDelivery.MasqueAccountPath(wireguardAccount); bool viaProxy = proxyUrl is { Length: > 0 };
        if (WarpDelivery.MasqueFileReady(target)) return new(true, "cached", "account file is there");
        var limit = timeout ?? TimeSpan.FromSeconds(8); var total = budget ?? TimeSpan.FromSeconds(25); var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!viaProxy && DateTime.UtcNow - _failedAt < RetryAfter) return new(false, "skipped", "the routes failed a moment ago");
        var routes = viaProxy ? new List<(string Name, string? Address, bool Fragmented)> { ("vpn", null, false) } : WarpApi.Routes(WarpRegistration.Found(addresses));
        int Took() => (int)clock.ElapsedMilliseconds;
        Task<byte[]> Send(string? address, byte[] body, bool fragmented, TimeSpan each, string method, string path, string? token)
            => viaProxy ? WarpApi.ThroughProxyAsync(body, proxyUrl!, each, method, path, token, ct) : (requester ?? WarpApi.ExchangeAsync)(address, body, fragmented, each, method, path, token, ct);

        async Task<((string Name, string? Address, bool Fragmented) Route, JsonObject Answer)?> OverRoutes((string Name, string? Address, bool Fragmented)? first, Func<string?, bool, TimeSpan, Task<JsonObject>> step)
        {
            var ordered = (first is { } f ? new List<(string Name, string? Address, bool Fragmented)> { f } : new()).Concat(routes.Where(r => first is null || r != first.Value)).ToList();
            foreach (var route in ordered)
            {
                ct.ThrowIfCancellationRequested(); var remaining = total - clock.Elapsed; if (remaining < TimeSpan.FromSeconds(2)) return null;
                try { return (route, await step(route.Address, route.Fragmented, limit < remaining / 2 ? limit : remaining / 2)); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { }
            }
            return null;
        }

        var deviceBody = WarpApi.RegistrationBody(Convert.ToBase64String(X25519.PublicKey(X25519.NewPrivateKey())));
        var registered = await OverRoutes(null, async (address, cut, each) =>
        {
            var answer = JsonNode.Parse(Encoding.UTF8.GetString(await Send(address, deviceBody, cut, each, "POST", WarpApi.Path, null))) as JsonObject;
            if (answer is null || !Kvn.Import.LinkParser.Truthy(answer["id"]) || !Kvn.Import.LinkParser.Truthy(answer["token"])) throw new InvalidDataException("the answer holds no device");
            return answer;
        });
        if (registered is null) { if (!viaProxy) _failedAt = DateTime.UtcNow; return new(false, "none", $"no route registered the device in {total.TotalSeconds:g} s", Took()); }
        var device = registered.Value.Answer; var deviceId = device["id"]!.ToString(); var token = device["token"]!.ToString();
        var (privateKey, publicKey) = NewKey();
        var body = Encoding.UTF8.GetBytes(new JsonObject { ["key"] = Convert.ToBase64String(publicKey), ["key_type"] = KeyType, ["tunnel_type"] = TunnelType, ["name"] = "PC" }.ToJsonString());
        var enrolled = await OverRoutes(registered.Value.Route, async (address, cut, each) => (JsonNode.Parse(Encoding.UTF8.GetString(await Send(address, body, cut, each, "PATCH", $"{WarpApi.Path}/{deviceId}", token))) as JsonObject) ?? throw new InvalidDataException("empty answer"));
        if (enrolled is null) { if (!viaProxy) _failedAt = DateTime.UtcNow; return new(false, registered.Value.Route.Name, $"the MASQUE key was not accepted in {total.TotalSeconds:g} s", Took()); }
        try { WriteAccount(target, privateKey, deviceId, token, enrolled.Value.Answer); } catch (Exception e) { return new(false, enrolled.Value.Route.Name, WarpApi.Short(e), Took()); }
        return new(true, enrolled.Value.Route.Name, "registered", Took());
    }
}
