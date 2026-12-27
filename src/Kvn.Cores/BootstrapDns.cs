using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Cores;

/// No trusted resolver answered.
public class BootstrapDnsException(string message) : IOException(message);
/// A trusted resolver confirmed that the name does not exist.
public sealed class BootstrapNameNotFoundException(string host) : BootstrapDnsException(host);

/// `Source`: literal | doh | system | cache.
public sealed record BootstrapResolution(IReadOnlyCollection<string> Addresses, string Source);

/// Port of `network/bootstrap_dns.py`: the address of a VPN server before the tunnel exists. The system resolver of a Russian network answers NXDOMAIN for
/// blocked names and plain DNS to public resolvers is intercepted, so the name is asked over DoH at the resolver's literal IP (no SNI on the wire, the
/// certificate is checked against the IP in its SAN), one resolver at a time like a browser, the next one only after an error or 0.8 s of silence.
/// The answer is remembered: when the protected path is unavailable and the system resolver lies or is silent, the last trusted address remains.
public sealed class BootstrapDns
{
    public static readonly string[] DohServers = { "8.8.8.8", "1.1.1.1", "94.140.14.14", "8.8.4.4", "1.0.0.1" };
    public const string DohPath = "/dns-query";
    public static readonly TimeSpan Hedge = TimeSpan.FromSeconds(0.8), CacheMaxAge = TimeSpan.FromDays(7), RefreshMinInterval = TimeSpan.FromMinutes(10);
    const int TypeA = 1, TypeAaaa = 28, RcodeNxDomain = 3;

    readonly string? _cachePath; readonly object _gate = new(); readonly Dictionary<string, string[]> _snapshot = new(); readonly Dictionary<string, DateTime> _refreshedAt = new();
    readonly Func<string, string, TimeSpan, CancellationToken, Task<HashSet<string>>> _lookup;
    bool _tamperingReported;
    /// The system resolver denies a name that a trusted answer knows: the network forges DNS (reported once per run).
    public event Action<string>? SystemDeniedName;
    public Func<string, CancellationToken, Task<HashSet<string>>> SystemLookup { get; set; } = SystemLookupAsync;

    public BootstrapDns(string? cachePath = null, Func<string, string, TimeSpan, CancellationToken, Task<HashSet<string>>>? lookup = null) { _cachePath = cachePath; _lookup = lookup ?? DohLookupAsync; }

    static string Normalize(string host) => (host ?? "").Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();

    // ---- wire format (RFC 1035 / 8484) ----
    public static byte[] BuildQuery(string name, int qtype)
    {
        var labels = new IdnMapping().GetAscii(Normalize(name)).Split('.', StringSplitOptions.RemoveEmptyEntries); var ms = new MemoryStream();
        Span<byte> head = stackalloc byte[12]; BinaryPrimitives.WriteUInt16BigEndian(head[2..], 0x0100); BinaryPrimitives.WriteUInt16BigEndian(head[4..], 1);   // ID 0: RFC 8484 wants it for cacheable answers
        ms.Write(head); foreach (var l in labels) { var b = Encoding.ASCII.GetBytes(l); ms.WriteByte((byte)b.Length); ms.Write(b); }
        ms.WriteByte(0); Span<byte> tail = stackalloc byte[4]; BinaryPrimitives.WriteUInt16BigEndian(tail, (ushort)qtype); BinaryPrimitives.WriteUInt16BigEndian(tail[2..], 1); ms.Write(tail); return ms.ToArray();
    }

    static int SkipName(byte[] p, int offset)
    {
        while (true) { int length = p[offset]; if ((length & 0xC0) == 0xC0) return offset + 2; if (length == 0) return offset + 1; offset += 1 + length; }
    }

    /// `(rcode, addresses)` of a DNS answer; garbage is a FormatException.
    public static (int Rcode, List<string> Addresses) ParseResponse(byte[] p)
    {
        try
        {
            int flags = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(2)), questions = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(4)), answers = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(6)); int offset = 12;
            for (int i = 0; i < questions; i++) offset = SkipName(p, offset) + 4;
            var addresses = new List<string>();
            for (int i = 0; i < answers; i++)
            {
                offset = SkipName(p, offset); int rtype = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(offset)), rdlength = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(offset + 8)); offset += 10;
                if (offset + rdlength > p.Length) throw new FormatException("truncated record");
                if ((rtype == TypeA && rdlength == 4) || (rtype == TypeAaaa && rdlength == 16)) addresses.Add(new IPAddress(p.AsSpan(offset, rdlength)).ToString());
                offset += rdlength;
            }
            return (flags & 0x000F, addresses);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { throw new FormatException("malformed DNS response"); }
    }

    static bool Usable(string address) { var ip = IPAddress.Parse(address); return !(ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || IPAddress.IsLoopback(ip) || (ip.AddressFamily == AddressFamily.InterNetwork ? ip.GetAddressBytes()[0] >= 224 : ip.IsIPv6Multicast)); }

    /// A then AAAA at one resolver. GET with `?dns=` (RFC 8484), HTTP/1.1, the certificate checked against the resolver's IP.
    static Task<HashSet<string>> DohLookupAsync(string server, string host, TimeSpan timeout, CancellationToken ct) => DohLookupAsync(server, host, timeout, ct, null);
    /// `prepare`: the way of the connections (`OwnTraffic.GoStraight`: past our own TUN).
    internal static async Task<HashSet<string>> DohLookupAsync(string server, string host, TimeSpan timeout, CancellationToken ct, Action<SocketsHttpHandler>? prepare)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = timeout }; prepare?.Invoke(handler);
        using var http = new HttpClient(handler) { Timeout = timeout }; var found = new HashSet<string>();
        foreach (var qtype in new[] { TypeA, TypeAaaa })
        {
            var encoded = Convert.ToBase64String(BuildQuery(host, qtype)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://{server}{DohPath}?dns={encoded}") { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact }; req.Headers.TryAddWithoutValidation("Accept", "application/dns-message");
            using var reply = await http.SendAsync(req, ct); if ((int)reply.StatusCode != 200) throw new BootstrapDnsException($"DoH {server}: HTTP {(int)reply.StatusCode}");
            var (rcode, addresses) = ParseResponse(await reply.Content.ReadAsByteArrayAsync(ct));
            if (rcode == RcodeNxDomain) { if (found.Count == 0) throw new BootstrapNameNotFoundException(host); break; }
            if (rcode != 0) throw new BootstrapDnsException($"DoH {server}: rcode {rcode}");
            foreach (var a in addresses) if (Usable(a)) found.Add(a);
        }
        return found;
    }

    /// The first non-empty answer; resolvers one at a time (five parallel TLS connections to public DoH at every connect were a recognizable pattern themselves).
    public async Task<HashSet<string>> ResolveDohAsync(string host, TimeSpan? timeout = null, IReadOnlyList<string>? servers = null, CancellationToken ct = default)
    {
        var t = timeout ?? TimeSpan.FromSeconds(3); var targets = new Queue<string>(servers ?? DohServers); int total = targets.Count; if (total == 0) throw new BootstrapDnsException("нет доверенных резолверов");
        var deadline = DateTime.UtcNow + t + TimeSpan.FromSeconds(1); var running = new List<Task<HashSet<string>>>(); int missing = 0; Exception? last = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Whoever loses the race may still fail after the answer is known; its error is looked at here, or it comes back as «a forgotten task» and is reported as a crash (HttpRequestException in DohLookupAsync, 1.0.2-1.0.4).
        void Ask() { var asked = _lookup(targets.Dequeue(), host, t, stop.Token); _ = asked.ContinueWith(x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); running.Add(asked); }
        while (targets.Count > 0 || running.Count > 0)
        {
            if (targets.Count > 0 && running.Count == 0) Ask();
            var remaining = deadline - DateTime.UtcNow; if (remaining <= TimeSpan.Zero) break;
            var wait = targets.Count > 0 ? (remaining < Hedge ? remaining : Hedge) : remaining;
            var done = await Task.WhenAny(running.Cast<Task>().Append(Task.Delay(wait, ct)));
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            if (done is not Task<HashSet<string>> finished) { if (targets.Count > 0) Ask(); continue; }   // silent: the next one joins, the first may still answer
            running.Remove(finished);
            try { var addresses = await finished; if (addresses.Count > 0) { stop.Cancel(); return addresses; } }
            catch (BootstrapNameNotFoundException e) { missing++; last = e; }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { last = e; }   // network, TLS, garbage: the next one
        }
        stop.Cancel();
        if (missing > 0 && missing == total) throw new BootstrapNameNotFoundException(host);
        throw new BootstrapDnsException($"нет ответа доверенных резолверов: {last?.Message}");
    }

    static async Task<HashSet<string>> SystemLookupAsync(string host, CancellationToken ct)
    {
        using var let = TrafficHold.LetSystemDnsOut(); var resolved = new HashSet<string>(); foreach (var a in await Dns.GetHostAddressesAsync(host, ct)) { var s = a.ToString(); if (Usable(s)) resolved.Add(s); } return resolved;
    }

    // ---- the cache of trusted answers ----
    JsonObject LoadHosts() { try { return JsonNode.Parse(File.ReadAllText(_cachePath!))?["hosts"] as JsonObject ?? new JsonObject(); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new JsonObject(); } }

    public IReadOnlyList<string> Lookup(string host)
    {
        host = Normalize(host); if (_cachePath is null) return Array.Empty<string>();
        JsonNode? entry; lock (_gate) entry = LoadHosts()[host]; if (entry is not JsonObject e) return Array.Empty<string>();
        if (!double.TryParse(e["saved_at"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved)) return Array.Empty<string>();
        var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - saved; if (age < 0 || age > CacheMaxAge.TotalSeconds) return Array.Empty<string>();
        var result = new List<string>(); foreach (var raw in e["addresses"] as JsonArray ?? new JsonArray()) if (IPAddress.TryParse(raw?.ToString(), out var ip) && Usable(ip.ToString()) && !result.Contains(ip.ToString())) result.Add(ip.ToString());
        return result;
    }

    public void Remember(string host, IEnumerable<string> addresses)
    {
        host = Normalize(host); var cleaned = addresses.Select(a => IPAddress.Parse(a).ToString()).Distinct().OrderBy(a => a.Contains(':')).ThenBy(a => a, StringComparer.Ordinal).ToList();
        if (host.Length == 0 || cleaned.Count == 0 || _cachePath is null) return;
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0; var entries = new JsonObject();
            foreach (var (name, node) in LoadHosts()) if (node is JsonObject o && double.TryParse(o["saved_at"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var at) && now - at is >= 0 and <= 7 * 24 * 3600) entries[name] = o.DeepClone();
            entries[host] = new JsonObject { ["addresses"] = new JsonArray(cleaned.Select(a => (JsonNode?)a).ToArray()), ["saved_at"] = now };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!); var tmp = _cachePath + ".tmp";
                File.WriteAllText(tmp, new JsonObject { ["version"] = 1, ["hosts"] = entries }.ToJsonString(new JsonSerializerOptions { WriteIndented = true })); File.Move(tmp, _cachePath, true);
            }
            catch (IOException) { }   // the cache is insurance: failing to write it must never hinder a connection
        }
    }

    /// Remembered addresses of a name, unchanged until the app is restarted: a background refresh must not change a config that is already built
    /// (plans that are the same in meaning would differ and cause a reconnect).
    public IReadOnlyList<string> CachedAddresses(string host)
    {
        host = Normalize(host); if (_cachePath is null || host.Length == 0 || IPAddress.TryParse(host, out _)) return Array.Empty<string>();
        lock (_gate) { if (!_snapshot.TryGetValue(host, out var s)) _snapshot[host] = s = Lookup(host).ToArray(); return s; }
    }

    /// Trusted DoH, then the system resolver, then the remembered address.
    public async Task<BootstrapResolution> ResolveAsync(string host, TimeSpan? timeout = null, CancellationToken ct = default, bool allowSystem = true)
    {
        host = Normalize(host); if (host.Length == 0) return new BootstrapResolution(Array.Empty<string>(), "literal");
        if (IPAddress.TryParse(host, out var literal)) return new BootstrapResolution(new[] { literal.ToString() }, "literal");
        Exception? trustedError = null; HashSet<string> addresses;
        try { addresses = await ResolveDohAsync(host, timeout, ct: ct); }
        catch (BootstrapNameNotFoundException) { throw; }   // a trusted resolver says the name is not there: neither the provider's answer nor an old cache is to be believed
        catch (Exception e) when (e is not OperationCanceledException) { trustedError = e; addresses = new(); }
        if (addresses.Count > 0) { Remember(host, addresses); return new BootstrapResolution(addresses, "doh"); }
        // A plain query to the provider only here, when the trusted path gave nothing, and only for the server connected to now
        // (the provider sees its IP in the handshake anyway). The names of other servers come from the cache, with no network.
        Exception? systemError = null;
        try { addresses = allowSystem ? await SystemLookup(host, ct) : new(); } catch (Exception e) when (e is SocketException or IOException) { systemError = e; addresses = new(); }
        if (addresses.Count > 0) return new BootstrapResolution(addresses, "system");   // not remembered: a system answer may be forged
        var cached = Lookup(host);
        if (cached.Count > 0)
        {
            if (systemError is SocketException { SocketErrorCode: SocketError.HostNotFound }) ReportTampering(host);
            return new BootstrapResolution(cached, "cache");
        }
        throw systemError ?? new BootstrapDnsException($"имя сервера не разрешено: {trustedError?.Message}");
    }

    void ReportTampering(string host) { lock (_gate) { if (_tamperingReported) return; _tamperingReported = true; } try { SystemDeniedName?.Invoke(host); } catch { } }

    /// Refreshes the remembered address in the background, at most once per ten minutes per name. The system resolver is not asked here: a plain
    /// query on every connect would tell the provider where we are going.
    public bool RefreshInBackground(string host)
    {
        host = Normalize(host); if (_cachePath is null || host.Length == 0 || IPAddress.TryParse(host, out _)) return false;
        lock (_gate) { if (_refreshedAt.TryGetValue(host, out var last) && DateTime.UtcNow - last < RefreshMinInterval) return false; _refreshedAt[host] = DateTime.UtcNow; }
        _ = Task.Run(async () => { try { var a = await ResolveDohAsync(host); if (a.Count > 0) Remember(host, a); } catch { } });
        return true;
    }
}
