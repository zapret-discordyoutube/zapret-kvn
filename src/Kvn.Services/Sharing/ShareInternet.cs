using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Kvn.Services.Updates;
namespace Kvn.Services.Sharing;

/// The update queue server as a «phone book» of neighbours over the internet (port of `share_registry.py`). Two requests, both over HTTPS and without the Windows proxy: `POST <base>/peers?product=..&version=..&port=..` («I share
/// this version on this port»; the server itself checks that the port can be reached and only then records the address the request came from) and `GET <base>/peers?product=..&version=..&limit=..` («who shares this version»).
/// The server's answer is not taken for the truth: the addresses pass the same check as all others (`PeerBook.CleanPeer`) and the files the check against the signed list.
public static class ShareRegistry
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    public static readonly HashSet<string> WhyCodes = new() { "via_upnp", "via_pcp", "via_natpmp", "no_router", "no_local_ip", "no_external_ip", "no_answer", "refused", "cgnat", "double_nat", "not_public", "other" };

    /// How a request is made: (url, method) -> (status, body) or throws.
    public delegate Task<(int Status, byte[] Body)> Opener(string url, string method, TimeSpan timeout);

    public static async Task<(int, byte[])> OpenAsync(string url, string method, TimeSpan timeout)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = timeout }) { Timeout = timeout }; client.DefaultRequestHeaders.UserAgent.ParseAdd(ShareProtocol.UserAgent);
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url), HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync(); var all = new MemoryStream(); var buffer = new byte[8192]; int n;
        while (all.Length <= PeerBook.MaxFileBytes + 1 && (n = await stream.ReadAsync(buffer)) > 0) all.Write(buffer, 0, n);
        return ((int)response.StatusCode, all.ToArray());
    }

    static string Url(string baseUrl, params (string, object)[] query) => $"{baseUrl.TrimEnd('/')}/peers?{string.Join('&', query.Select(q => $"{q.Item1}={Uri.EscapeDataString(q.Item2.ToString() ?? "")}"))}";

    /// Records on all known servers (the main one and the mirrors); true = at least one accepted. Everywhere, not on the first that answered: each server has its own book and a block of one must not hide the sharer from those who ask another.
    public static async Task<bool> RegisterAsync(IEnumerable<string> bases, string product, string version, int port, TimeSpan? timeout = null, Opener? opener = null)
    {
        bool accepted = false; foreach (var b in bases) { try { var (status, _) = await (opener ?? OpenAsync)(Url(b, ("product", product), ("version", version), ("port", port)), "POST", timeout ?? Timeout); accepted = accepted || status == 200; } catch (Exception) { } }
        return accepted;
    }

    /// One word to the server: why the internet sharing did not open (or how it opened). A counter for the developers to see what people lack most often (UPnP, a global address). It leaves only while the internet sharing is on;
    /// the word holds no address, name or identifier. The server counts the word once a day from one address without remembering the address itself.
    public static async Task<bool> ReportWhyAsync(IEnumerable<string> bases, string product, string version, string code, TimeSpan? timeout = null, Opener? opener = null)
    {
        if (!WhyCodes.Contains(code)) return false; bool accepted = false;
        foreach (var b in bases) { try { var (status, _) = await (opener ?? OpenAsync)(Url(b, ("product", product), ("version", version), ("why", code)), "POST", timeout ?? Timeout); accepted = accepted || status == 200; } catch (Exception) { } }
        return accepted;
    }

    /// Who shares this version: the lists of all the servers that answered, without repeats, up to `limit` addresses.
    public static async Task<List<(string Host, int Port)>> LookupAsync(IEnumerable<string> bases, string product, string version, int limit = 16, TimeSpan? timeout = null, Opener? opener = null, bool allowLocal = false)
    {
        var found = new List<(string, int)>();
        foreach (var b in bases)
        {
            if (found.Count >= limit) break;
            try
            {
                var (status, body) = await (opener ?? OpenAsync)(Url(b, ("product", product), ("version", version), ("limit", limit)), "GET", timeout ?? Timeout); if (status != 200) continue;
                foreach (var peer in PeerBook.ParsePeerReply(body, allowLocal).Peers) if (!found.Contains(peer)) found.Add(peer);
            }
            catch (Exception) { }
        }
        return found.Take(limit).ToList();
    }
}

/// Finding neighbours over the internet and the internet side of the sharing (port of `share_internet.py`). Order, until enough live neighbours with the right version are found: the addresses in the book on disk (`PeerBook.Pick`);
/// if few, the queue server is asked to name those who share this version; every candidate is checked with an address exchange over TLS: it answers with a list of others (they go into the book), its product and version. No such
/// version means it is useless to us; no answer, a strike in the book. The check runs in parallel with a short term: the search must not delay the usual update from the servers, so the whole search has one time budget.
public static class ShareInternet
{
    public const int Want = 6; public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3), Budget = TimeSpan.FromSeconds(5), Heartbeat = TimeSpan.FromMinutes(20);

    /// The address exchange with one neighbour: (the addresses, the product, the version) or null if it did not answer.
    public static async Task<(List<(string Host, int Port)> Peers, string Product, string Version)?> ProbeAsync(string host, int port, TimeSpan? timeout = null, bool allowLocal = false)
    {
        try
        {
            using var client = ShareCert.Client(timeout ?? ProbeTimeout); using var reply = await client.GetAsync($"https://{(host.Contains(':') ? $"[{host}]" : host)}:{port}{ShareProtocol.PeersRoute}", HttpCompletionOption.ResponseHeadersRead); if ((int)reply.StatusCode != 200) return null;
            await using var stream = await reply.Content.ReadAsStreamAsync(); var all = new MemoryStream(); var buffer = new byte[8192]; int n;
            while (all.Length <= 65 * 1024 && (n = await stream.ReadAsync(buffer)) > 0) all.Write(buffer, 0, n);
            return PeerBook.ParsePeerReply(all.ToArray(), allowLocal);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException) { return null; }
    }

    public delegate Task<(List<(string, int)>, string, string)?> Prober(string host, int port);

    /// Live neighbours over the internet with the right version (up to `want`); the book is updated on the way.
    public static async Task<List<Neighbour>> FindAsync(PeerBook book, string product, string? version, IReadOnlyList<string>? bases = null, int want = Want, TimeSpan? budget = null, Prober? probe = null, Func<IReadOnlyList<string>, string, string, Task<List<(string, int)>>>? lookup = null)
    {
        var deadline = DateTime.UtcNow + (budget ?? Budget); var candidates = book.Pick(want * 2);
        if (candidates.Count < want * 2 && bases is { Count: > 0 })
        {
            var peers = lookup is not null ? await lookup(bases, product, version ?? "*") : (await ShareRegistry.LookupAsync(bases, product, version ?? "*")).Select(p => (p.Host, p.Port)).ToList(); foreach (var (h, p) in peers) book.Add(h, p); candidates = book.Pick(want * 2);
        }
        var found = new List<Neighbour>(); if (candidates.Count == 0) return found;
        probe ??= async (h, p) => { var r = await ProbeAsync(h, p); return r is null ? null : (r.Value.Peers.Select(x => (x.Host, x.Port)).ToList(), r.Value.Product, r.Value.Version); };
        var gate = new SemaphoreSlim(4) /* not disposed: probes still running when the search ends must be able to release it */; var tasks = candidates.Select(c => Task.Run(async () => { await gate.WaitAsync(); try { return (c, Answer: await probe(c.Host, c.Port)); } finally { gate.Release(); } })).ToList(); var pending = tasks.ToList();
        while (pending.Count > 0 && found.Count < want && DateTime.UtcNow < deadline)
        {
            var left = deadline - DateTime.UtcNow; var any = Task.WhenAny(pending); if (await Task.WhenAny(any, Task.Delay(left)) != any) break;
            var done = await any; pending.Remove(done); (string Host, int Port) c; (List<(string, int)>, string, string)? answer;
            try { (c, answer) = await done; } catch (Exception) { continue; }
            if (answer is null) { book.Bad(c.Host, c.Port); continue; }
            book.Good(c.Host, c.Port); var (peers, theirProduct, theirVersion) = answer.Value; foreach (var other in peers.Take(PeerBook.MaxShared)) book.Add(other.Item1, other.Item2);
            if (theirProduct == product && (version is null || theirVersion == version) && found.Count < want) found.Add(new Neighbour(c.Host, c.Port, true));
        }
        return found;
    }
}

/// The internet sharing: a TLS file server, the port forwarding on the router, a record on the queue server. It comes up only if the router opened the port and its external address is global (`PortMapper`): otherwise it cannot be reached
/// from outside and there is nothing to share (port of `InternetSide` of `share_internet.py`).
public sealed class InternetSide(string product, PeerBook book, Func<IReadOnlyList<string>>? bases = null, Func<int, bool>? openFirewall = null, Func<object?>? closeFirewall = null, Func<int, PortMapper>? mapperFactory = null,
    string host = "0.0.0.0", TimeSpan? heartbeat = null, Action<string>? report = null, bool allowLoopback = false, Func<X509Certificate2>? tlsFactory = null, ShareRegistry.Opener? opener = null)
{
    public const int NotesKept = 6;
    readonly object _lock = new(); ShareServer? _server; PortMapper? _mapper; CancellationTokenSource? _stop, _starting; string _lastWhy = "";
    public readonly Queue<(double When, string Text)> Notes = new();   // what and why did not work: seen on the sharing page
    public Mapping? Mapping { get; private set; }
    public string Version { get; private set; } = "";
    public bool Running => _server is not null;
    public int? Port => _server?.Port;
    IReadOnlyList<string> Bases() => bases?.Invoke() ?? Array.Empty<string>();

    void Report(string text) { lock (Notes) { Notes.Enqueue((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, text)); while (Notes.Count > NotesKept) Notes.Dequeue(); } report?.Invoke(text); }
    public IReadOnlyList<string> NoteTexts() { lock (Notes) return Notes.Select(n => n.Text).ToList(); }

    void DropFirewallRule() { try { closeFirewall?.Invoke(); } catch (Exception) { } }   // the cleanup must not break the stop

    /// One word to the server: why the port did not open (or how it opened). Does not hold up the start and is not repeated for nothing; the addresses of the servers may be unknown at start, so the task waits for them up to a minute.
    void TellWhy(string code, string version, TimeSpan? wait = null, int tries = 12)
    {
        if (code.Length == 0 || code == _lastWhy) return; _lastWhy = code;
        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < tries; attempt++)
            {
                try { var b = Bases(); if (b.Count > 0) { await ShareRegistry.ReportWhyAsync(b, product, version, code, opener: opener); return; } } catch (Exception) { return; }   // the counter is optional
                if (attempt + 1 < tries) await Task.Delay(wait ?? TimeSpan.FromSeconds(5));
            }
        });
    }

    public async Task<bool> StartAsync(InstalledFiles files, string version, Func<(byte[], byte[])?>? manifestProvider = null, ActivityLog? activity = null)
    {
        var server = new ShareServer(files, host, 0, _ => true, allowLoopback, ShareServer.MaxStreams, (tlsFactory is not null ? tlsFactory() : ShareCert.MakeSelfSigned()), book.SampleAll, (product, version), manifestProvider, activity, "internet");
        server.Start();   // at once: stopping a server that was never started would hang
        PortMapper mapper; Mapping? mapping; PortMapper? seen = null; var starting = new CancellationTokenSource(); lock (_lock) _starting = starting;
        try
        {
            if (openFirewall is not null && !openFirewall(server.Port)) Report("Раздача по интернету: правило брандмауэра не добавилось, работаем без него");
            mapper = seen = mapperFactory?.Invoke(server.Port) ?? new PortMapper(server.Port);
            // the router search can take many seconds (UPnP, then NAT-PMP, blocking sockets): it runs apart and can be abandoned, so that closing the program never waits for it
            mapping = await Task.Run(() => mapper.StartAsync()).WaitAsync(starting.Token); TellWhy(mapper.Code, version);
            if (mapping is null) { Report($"Раздача по интернету недоступна: {(mapper.Reason.Length > 0 ? mapper.Reason : "роутер не открыл порт или у вас нет «белого» адреса")}"); server.Dispose(); DropFirewallRule(); return false; }
        }
        catch { server.Dispose(); DropFirewallRule(); if (seen is not null) _ = Task.Run(async () => { try { await seen.StopAsync(); } catch (Exception) { } }); throw; }
        finally { lock (_lock) { if (ReferenceEquals(_starting, starting)) _starting = null; } starting.Dispose(); }
        lock (_lock) { _server = server; _mapper = mapper; Mapping = mapping; Version = version; _stop = new CancellationTokenSource(); }
        var stop = _stop!.Token; _ = Task.Run(() => KeepRegisteredAsync(stop));
        Report($"Раздача по интернету включена: {mapping.ExternalIp}:{mapping.ExternalPort}");
        return true;
    }

    async Task KeepRegisteredAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var b = Bases(); var m = Mapping; if (b.Count > 0 && m is not null) { try { await ShareRegistry.RegisterAsync(b, product, Version, m.ExternalPort, opener: opener); } catch (Exception) { } }   // the record on the server is optional
                await Task.Delay(heartbeat ?? ShareInternet.Heartbeat, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// Abandons a start that is still searching for the router (called first by the closing of the program, before it waits for anything else).
    public void CancelStart() { CancellationTokenSource? c; lock (_lock) c = _starting; try { c?.Cancel(); } catch (ObjectDisposedException) { } }

    public async Task StopAsync()
    {
        ShareServer? server; PortMapper? mapper; CancellationTokenSource? stop;
        lock (_lock) { server = _server; mapper = _mapper; stop = _stop; _server = null; _mapper = null; Mapping = null; _stop = null; }
        stop?.Cancel();
        if (mapper is not null) { try { await mapper.StopAsync(); } catch (Exception) { } }
        if (server is not null) { try { server.Dispose(); } catch (Exception) { } DropFirewallRule(); }
        try { book.Save(); } catch (IOException) { }
    }
}
