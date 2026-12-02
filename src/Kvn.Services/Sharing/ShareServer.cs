using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Services.Updates;
namespace Kvn.Services.Sharing;

/// Checksums of files by path, size and modification time (port of `zapret_update/plan.HashCache`; the file format is the same: `{path: [size, mtime_ns, sha256]}`).
public sealed class HashCache(string? path = null)
{
    readonly Dictionary<string, (long Size, long MTimeNs, string Sha)> _items = Load(path); readonly object _lock = new(); bool _dirty;
    static Dictionary<string, (long, long, string)> Load(string? path)
    {
        var items = new Dictionary<string, (long, long, string)>();
        if (path is null) return items;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject o)
                foreach (var kv in o) if (kv.Value is JsonArray { Count: 3 } a && a[0] is JsonValue s && s.TryGetValue<long>(out var size) && a[1] is JsonValue m && m.TryGetValue<long>(out var mt) && a[2] is JsonValue h && h.TryGetValue<string>(out var sha)) items[kv.Key] = (size, mt, sha);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { items.Clear(); }
        return items;
    }

    static long MTimeNs(FileInfo info) => (info.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100;

    public string? Sha256(string file)
    {
        FileInfo info; try { info = new FileInfo(file); if (!info.Exists) return null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        lock (_lock) { if (_items.TryGetValue(file, out var known) && known.Size == info.Length && known.MTimeNs == MTimeNs(info)) return known.Sha; }
        string value; try { using var stream = File.OpenRead(file); value = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        lock (_lock) { _items[file] = (info.Length, MTimeNs(info), value); _dirty = true; }
        return value;
    }

    /// Writes the cache when a checksum was computed since the last write (a file of 100 MB is not hashed again at the next start).
    public void SaveIfDirty() { lock (_lock) { if (!_dirty) return; _dirty = false; } try { Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    public void Save()
    {
        if (path is null) return;
        JsonObject o; lock (_lock) { o = new JsonObject(); foreach (var kv in _items) o[kv.Key] = new JsonArray(kv.Value.Size, kv.Value.MTimeNs, kv.Value.Sha); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, o.ToJsonString(), new UTF8Encoding(false)); File.Move(tmp, path, true);
    }
}

/// The files of the installed version, by checksum. A neighbour never names a file on disk: the server looks the checksum up among the files of its own signed list, so nothing but the program's files can be read
/// and nobody leaves the program's folder.
public sealed class InstalledFiles
{
    readonly string _root; readonly HashCache _hashes; readonly Dictionary<string, FileEntry> _bySha = new();
    public InstalledFiles(string root, IEnumerable<FileEntry> entries, HashCache? hashes = null) { _root = root; _hashes = hashes ?? new HashCache(); foreach (var e in entries) _bySha.TryAdd(e.Sha256, e); }
    public bool Contains(string sha256) => _bySha.ContainsKey(sha256);
    /// The path of the file from the signed list (for the journal); a foreign name never gets here.
    public string NameOf(string sha256) => _bySha.TryGetValue(sha256, out var e) ? e.Path : "";
    /// The open file and its size, if it is there and unchanged.
    public (FileStream Stream, long Size)? Open(string sha256)
    {
        if (!_bySha.TryGetValue(sha256, out var entry)) return null;
        var path = Path.Combine(new[] { _root }.Concat(ReleaseManifest.SafeRelativePath(entry.Path).Split('/')).ToArray());
        try { var info = new FileInfo(path); if (!info.Exists || info.Length != entry.Size) return null; var actual = _hashes.Sha256(path); _hashes.SaveIfDirty(); if (actual != sha256) return null; return (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), entry.Size); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// The one-off self-signed certificate of the internet sharing (port of `share_cert.py`). Between computers on the internet the transfer runs over TLS so that from outside it is ordinary encrypted HTTPS, not plain HTTP with
/// recognisable words. The certificate proves nothing: the neighbour may be anyone. Trust comes only from the SHA-256 of a file in the signed list, so the client does not check the certificate. A new one for every start, with a
/// random name and term, so that different computers share no fingerprint. (Python builds an Ed25519 one by hand; Windows' TLS stack cannot serve those, so this one is ECDSA P-256: nobody checks it either way.)
public static class ShareCert
{
    public static X509Certificate2 MakeSelfSigned(DateTime? now = null)
    {
        var moment = now ?? DateTime.UtcNow; using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(), key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(moment.AddDays(-(1 + RandomNumberGenerator.GetInt32(60))), moment.AddDays(180 + RandomNumberGenerator.GetInt32(400)));
        // an ephemeral key cannot be used by the Windows TLS stack: round-trip through PKCS#12 gives it a usable one
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    /// The client does not check the certificate (see above).
    public static HttpClient Client(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero, ConnectTimeout = timeout, SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true, EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13 } };
        var client = new HttpClient(handler) { Timeout = timeout }; client.DefaultRequestHeaders.UserAgent.ParseAdd(ShareProtocol.UserAgent); return client;
    }
}

/// Serves the files of the installed version to other copies of the program (port of `share_serve.py`). One route, `GET /zapret-share/1/file/<sha256>`; foreign addresses are refused (`admits`); at most `MaxStreams`
/// files at once, the rest get 503; a file is given only if it on disk is still the one in the list (404 otherwise); `Range: bytes=N-` resumes. HTTP/1.0, one request per connection; with a certificate the same over TLS.
public sealed class ShareServer : IDisposable
{
    public const string Route = ShareProtocol.FileRoute; public const int MaxStreams = 2, Chunk = 256 * 1024;
    static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.Compiled), RangeRe = new(@"^bytes=(\d+)-$", RegexOptions.Compiled);
    readonly InstalledFiles _files; readonly Func<string, bool> _admits; readonly SemaphoreSlim _slots; readonly X509Certificate2? _certificate;
    readonly Func<IEnumerable<(string Host, int Port)>>? _peers; readonly (string Product, string Version) _identity; readonly Func<(byte[] Raw, byte[] Signature)?>? _manifest;
    /// More connections than this at once are closed at the door: a neighbour that opens many sockets and says nothing must not keep the machine's threads (the Python server has no such cap).
    public const int MaxConnections = 64; readonly SemaphoreSlim _doors = new(MaxConnections, MaxConnections);
    readonly ActivityLog? _activity; readonly string _via; readonly TcpListener _listener; readonly CancellationTokenSource _cts = new(); Task? _loop;
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(15);

    public ShareServer(InstalledFiles files, string host = "0.0.0.0", int port = 0, Func<string, bool>? admits = null, bool allowLoopback = false, int maxStreams = MaxStreams, X509Certificate2? tlsCertificate = null,
        Func<IEnumerable<(string, int)>>? peersProvider = null, (string, string)? identity = null, Func<(byte[], byte[])?>? manifestProvider = null, ActivityLog? activity = null, string via = "lan")
    {
        _files = files; _admits = admits ?? (a => ShareProtocol.IsLanAddress(a, allowLoopback)); _slots = new SemaphoreSlim(Math.Max(1, maxStreams)); _certificate = tlsCertificate; _peers = peersProvider;
        _identity = identity ?? ("", ""); _manifest = manifestProvider is null ? null : () => manifestProvider(); _activity = activity; _via = via;
        _listener = new TcpListener(IPAddress.Parse(host), port); _listener.Start(128);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start() => _loop = Task.Run(AcceptLoop);

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client; try { client = await _listener.AcceptTcpClientAsync(_cts.Token); } catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
            if (!_doors.Wait(0)) { client.Dispose(); continue; }
            _ = Task.Run(async () => { try { await Handle(client); } finally { _doors.Release(); } });
        }
    }

    sealed class Request { public string Result = "ok", What = "request", Detail = ""; public long Sent; }

    async Task Handle(TcpClient client)
    {
        using var _ = client; var peer = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        try
        {
            client.NoDelay = true; Stream stream = client.GetStream();
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); idle.CancelAfter(IdleTimeout);   // a silent connection does not keep a thread for ever
            if (_certificate is not null) { var tls = new SslStream(stream, false); await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate, EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13 }, idle.Token); stream = tls; }
            var head = await ReadHead(stream, idle.Token); if (head is null) return;
            var lines = head.Split("\r\n"); var first = lines[0].Split(' ');
            if (first.Length < 2) { await Write(stream, "HTTP/1.0 400 Bad Request\r\nContent-Length: 0\r\n\r\n"); return; }
            if (first[0] != "GET") { await Write(stream, "HTTP/1.0 501 Unsupported method\r\nContent-Length: 0\r\n\r\n"); return; }
            var request = new Request(); string rangeHeader = "";
            foreach (var line in lines.Skip(1)) { var colon = line.IndexOf(':'); if (colon > 0 && line[..colon].Trim().Equals("Range", StringComparison.OrdinalIgnoreCase)) rangeHeader = line[(colon + 1)..].Trim(); }
            try { await Answer(stream, peer, first[1], rangeHeader, request, _cts.Token); }
            finally { _activity?.Add("in", _via, peer, request.What, request.Detail, request.Sent, request.Result); }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or ObjectDisposedException or SocketException or InvalidOperationException) { }   // a drop or a foreign handshake is no reason to complain
    }

    static async Task<string?> ReadHead(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[1024]; var all = new MemoryStream();
        while (all.Length < 64 * 1024)
        {
            int n = await stream.ReadAsync(buffer, ct); if (n == 0) return null; all.Write(buffer, 0, n);
            var text = Encoding.Latin1.GetString(all.GetBuffer(), 0, (int)all.Length); var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal); if (end >= 0) return text[..end];
            var bare = text.IndexOf("\n\n", StringComparison.Ordinal); if (bare >= 0) return text[..bare].Replace("\n", "\r\n");
        }
        return null;
    }

    static Task Write(Stream stream, string text) => WriteIdle(stream, Encoding.Latin1.GetBytes(text), CancellationToken.None);

    /// A write that makes no progress for 15 s ends (like the socket timeout of Python's handler): a stuck receiver does not keep the connection for ever, a long transfer is not cut.
    static async Task WriteIdle(Stream stream, ReadOnlyMemory<byte> data, CancellationToken ct) { using var c = CancellationTokenSource.CreateLinkedTokenSource(ct); c.CancelAfter(IdleTimeout); await stream.WriteAsync(data, c.Token); }

    async Task Refuse(Stream stream, int code, Request r)
    {
        r.Result = code switch { 403 => "refused", 404 => "not_found", 416 => "refused", 503 => "busy", _ => "failed" };
        await Write(stream, $"HTTP/1.0 {code} {code switch { 403 => "Forbidden", 404 => "Not Found", 416 => "Requested Range Not Satisfiable", 503 => "Service Unavailable", _ => "Error" }}\r\nContent-Length: 0\r\n\r\n");
    }

    async Task Answer(Stream stream, string peer, string rawPath, string rangeHeader, Request r, CancellationToken ct)
    {
        if (!_admits(peer)) { await Refuse(stream, 403, r); return; }
        var path = rawPath.Split('?', 2)[0];
        if (path == ShareProtocol.PeersRoute && _peers is not null) { r.What = "peers"; await SendJson(stream, PeerBook.EncodePeerList(_peers().ToList(), _identity.Product, _identity.Version), r); return; }
        if (path == ShareProtocol.ManifestRoute && _manifest is not null)
        {
            r.What = "manifest"; var blob = _manifest(); if (blob is null) { await Refuse(stream, 404, r); return; }
            await SendJson(stream, ShareProtocol.EncodeManifestReply(blob.Value.Raw, blob.Value.Signature), r); return;
        }
        var name = path.StartsWith(Route, StringComparison.Ordinal) ? path[Route.Length..] : ""; if (!Hex64.IsMatch(name)) { await Refuse(stream, 404, r); return; }
        r.What = "file"; r.Detail = _files.NameOf(name);
        if (!_slots.Wait(0)) { await Refuse(stream, 503, r); return; }
        try
        {
            var opened = _files.Open(name); if (opened is null) { await Refuse(stream, 404, r); return; }
            await using var handle = opened.Value.Stream; await SendFile(stream, handle, opened.Value.Size, rangeHeader, r, ct);
        }
        finally { _slots.Release(); }
    }

    static async Task SendJson(Stream stream, byte[] body, Request r)
    {
        await Write(stream, $"HTTP/1.0 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n");
        try { await WriteIdle(stream, body, CancellationToken.None); r.Sent = body.Length; } catch (Exception e) when (e is IOException or OperationCanceledException) { r.Result = "interrupted"; }
    }

    async Task SendFile(Stream stream, FileStream handle, long size, string rangeHeader, Request r, CancellationToken ct)
    {
        long start = 0; var m = RangeRe.Match(rangeHeader);
        if (m.Success) { if (!long.TryParse(m.Groups[1].Value, out start) || start >= size) { await Refuse(stream, 416, r); return; } /* Python lets start == size through with a malformed 206 */ }
        var head = new StringBuilder(start > 0 ? "HTTP/1.0 206 Partial Content\r\n" : "HTTP/1.0 200 OK\r\n").Append("Content-Type: application/octet-stream\r\n").Append($"Content-Length: {size - start}\r\n");
        if (start > 0) head.Append($"Content-Range: bytes {start}-{size - 1}/{size}\r\n"); head.Append("\r\n");
        await Write(stream, head.ToString()); handle.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[Chunk]; int n;
        try { while ((n = await handle.ReadAsync(buffer, ct)) > 0) { await WriteIdle(stream, buffer.AsMemory(0, n), ct); r.Sent += n; } }
        catch (Exception e) when (e is IOException or OperationCanceledException) { r.Result = "interrupted"; }   // the receiver left: that is its right
    }

    public void Stop() { _cts.Cancel(); try { _listener.Stop(); } catch (SocketException) { } try { _loop?.Wait(2000); } catch (AggregateException) { } }
    public void Dispose() { Stop(); _certificate?.Dispose(); _cts.Dispose(); }
}
