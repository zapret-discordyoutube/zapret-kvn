using System.Security.Cryptography;
using Kvn.Services.Updates;
namespace Kvn.Services.Sharing;

/// A file the update needs: its entry in the signed list and, if there is one, the patch that would turn the installed file into it (the server's patch is worth more than a neighbour's whole file when it is much smaller).
public sealed record ShareWant(FileEntry Entry, PatchEntry? Patch = null);

public sealed class PeerRelease(Manifest manifest, byte[] raw, byte[] signature, string source) { public Manifest Manifest { get; } = manifest; public byte[] Raw { get; } = raw; public byte[] Signature { get; } = signature; public string Source { get; } = source; }

/// Taking things from neighbours (ports of `share_manifest.fetch_from_peers`, `share_prefill`, `share_client`). A neighbour is never trusted: the signed list is accepted only with a good signature of a built-in key, our product
/// and channel, a version strictly newer than the installed one and not older than `MaxAgeDays` since it was built; a file is accepted only if its size and SHA-256 match the signed list. Cheating, a drop and silence do not break
/// the update: the neighbour is struck out and the file comes from the server.
public static class ShareClient
{
    public const int MaxAgeDays = 45, AskLimit = 6, MinSize = 16 * 1024, PatchGain = 4, StrikesToDrop = 2, Threads = 2, Chunk = 256 * 1024;
    public static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(4), StallTimeout = TimeSpan.FromSeconds(3);

    static string Base(Neighbour n) => $"{(n.Tls ? "https" : "http")}://{(n.Host.Contains(':') ? $"[{n.Host}]" : n.Host)}:{n.Port}";

    static async Task<(byte[], byte[])?> AskAsync(Neighbour neighbour, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var client = ShareCert.Client(timeout); using var reply = await client.GetAsync(Base(neighbour) + ShareProtocol.ManifestRoute, HttpCompletionOption.ResponseHeadersRead, ct); if ((int)reply.StatusCode != 200) return null;
            await using var stream = await reply.Content.ReadAsStreamAsync(ct); var all = new MemoryStream(); var buffer = new byte[16 * 1024]; int n;
            while (all.Length <= ShareProtocol.MaxReplyBase && (n = await stream.ReadAsync(buffer, ct)) > 0) all.Write(buffer, 0, n);
            return ShareProtocol.DecodeManifestReply(all.ToArray());
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException) { return null; }
    }

    /// The newest genuine signed list of a release among the neighbours, or null.
    public static async Task<PeerRelease?> FetchFromPeersAsync(IEnumerable<Neighbour> neighbours, IReadOnlyDictionary<string, byte[]> trusted, string product, string channel, string currentVersion, double maxAgeDays = MaxAgeDays,
        Func<double>? now = null, TimeSpan? timeout = null, int limit = AskLimit, Func<Neighbour, TimeSpan, Task<(byte[], byte[])?>>? ask = null, CancellationToken ct = default)
    {
        PeerRelease? best = null; var clock = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        foreach (var neighbour in neighbours.Take(Math.Max(limit, 0)))
        {
            // the signature below is the signature FILE as the neighbour hands it over: text bytes, not the raw 64 bytes
            (byte[], byte[])? answer; try { answer = await (ask?.Invoke(neighbour, timeout ?? AskTimeout) ?? AskAsync(neighbour, timeout ?? AskTimeout, ct)); } catch (Exception e) when (e is not OperationCanceledException) { answer = null; }
            if (answer is null) continue; var (raw, signature) = answer.Value; Manifest manifest;
            try { manifest = ReleaseManifest.LoadSigned(raw, System.Text.Encoding.ASCII.GetString(signature), trusted, product, channel, currentVersion); } catch (Exception e) when (e is ManifestException or ArgumentException or FormatException) { continue; }
            if (manifest.Created < clock() - maxAgeDays * 86400) continue;
            if (best is null || ReleaseManifest.CompareVersions(manifest.Version, best.Manifest.Version) > 0) best = new PeerRelease(manifest, raw, signature, $"{neighbour.Host}:{neighbour.Port}");
        }
        return best;
    }

    // ---- files into `ready/` before the usual download ----
    public sealed record PrefillResult(int Files = 0, long Bytes = 0);
    sealed class Mismatch(string why) : Exception(why); sealed class Absent : Exception;

    /// Small files are not worth the request; a patch much smaller than the file is better from the server (an 85 MB program file is updated by a 2 MB patch).
    public static bool WorthAsking(ShareWant want) => want.Entry.Size >= MinSize && !(want.Patch is not null && want.Entry.Size > want.Patch.Size * PatchGain);

    sealed class Pool(IEnumerable<Neighbour> items)
    {
        readonly List<Neighbour> _items = items.Distinct().ToList(); readonly Dictionary<Neighbour, int> _strikes = items.Distinct().ToDictionary(n => n, _ => 0); readonly object _lock = new();
        public List<Neighbour> Alive() { lock (_lock) return _items.Where(n => _strikes[n] < StrikesToDrop).ToList(); }
        public void Strike(Neighbour n, bool heavy = false) { lock (_lock) _strikes[n] = heavy ? StrikesToDrop : _strikes[n] + 1; }
    }

    static async Task DownloadAsync(Neighbour neighbour, ShareWant want, string part, TimeSpan timeout, Func<bool> cancelled, CancellationToken ct)
    {
        var entry = want.Entry; using var client = ShareCert.Client(Timeout.InfiniteTimeSpan);
        using var request = new HttpRequestMessage(HttpMethod.Get, Base(neighbour) + ShareProtocol.FileRoute + entry.Sha256);
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct); connect.CancelAfter(timeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connect.Token);
        var code = (int)response.StatusCode; if (code is 404 or 503) throw new Absent(); if (code != 200) throw new Mismatch($"ответ {code}");
        if (response.Content.Headers.ContentLength != entry.Size) throw new Mismatch("размер не тот, что в списке выпуска");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); long have = 0; var buffer = new byte[Chunk];
        await using (var stream = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write))
        {
            while (true)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct); stall.CancelAfter(timeout);   // no byte for the stall time = the neighbour is stuck
                int n = await stream.ReadAsync(buffer, stall.Token); if (n == 0) break; if (cancelled()) throw new Absent();
                have += n; hash.AppendData(buffer, 0, n); await file.WriteAsync(buffer.AsMemory(0, n), ct);
            }
        }
        if (have != entry.Size || Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != entry.Sha256) throw new Mismatch("содержимое не совпало с суммой из списка выпуска");
    }

    /// Puts into `ready/` all that the neighbours have; the rest is the job of the usual download. `everything`: ask for what is usually cheaper from the server too (small files, files with a small patch): done when there are no servers.
    public static async Task<PrefillResult> PrefillAsync(IEnumerable<ShareWant> wants, string workDir, IReadOnlyList<Neighbour> neighbours, TimeSpan? timeout = null, Func<bool>? cancelled = null, int threads = Threads, bool everything = false, ActivityLog? activity = null, Action<string>? why = null, CancellationToken ct = default)
    {
        if (neighbours.Count == 0) return new PrefillResult(); var limit = timeout ?? StallTimeout; cancelled ??= () => false;
        var ready = Path.Combine(workDir, "ready"); var parts = Path.Combine(workDir, "parts"); Directory.CreateDirectory(ready); Directory.CreateDirectory(parts);
        var unique = new Dictionary<string, ShareWant>(); foreach (var w in wants) if (everything || WorthAsking(w)) unique.TryAdd(w.Entry.Sha256, w);
        var pool = new Pool(neighbours); int files = 0; long bytes = 0;
        // two workers by default, each takes its share of the files
        await Task.WhenAll(unique.Values.Chunk(Math.Max(1, (unique.Count + Math.Max(1, threads) - 1) / Math.Max(1, threads))).Select(async group => { foreach (var w in group) await KeepAsync(w); }));
        return new PrefillResult(files, bytes);

        async Task KeepAsync(ShareWant want)
        {
            var sha = want.Entry.Sha256; var target = Path.Combine(ready, sha); if (File.Exists(target)) return; var part = Path.Combine(parts, sha + ".lan.part");
            void Note(Neighbour n, string result, long size = 0) => activity?.Add("out", n.Tls ? "internet" : "lan", n.Host, "file", want.Entry.Path, size, result);
            foreach (var neighbour in pool.Alive())
            {
                if (cancelled() || ct.IsCancellationRequested) return;   // a neighbour or a local disk that fails never breaks the update: the file then comes from the server
                try { await DownloadAsync(neighbour, want, part, limit, cancelled, ct); File.Move(part, target, true); Note(neighbour, "ok", want.Entry.Size); Interlocked.Increment(ref files); Interlocked.Add(ref bytes, want.Entry.Size); return; }
                catch (Absent) { Note(neighbour, "not_found"); why?.Invoke("absent"); }
                catch (Mismatch m) { Note(neighbour, "failed"); pool.Strike(neighbour, true); why?.Invoke("mismatch: " + m.Message); }
                catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested)) { Note(neighbour, "failed"); pool.Strike(neighbour); why?.Invoke(e.GetType().Name + ": " + e.Message + (e.InnerException is null ? "" : " / " + e.InnerException.Message)); }
                finally { try { File.Delete(part); } catch (IOException) { } }
            }
        }
    }
}
