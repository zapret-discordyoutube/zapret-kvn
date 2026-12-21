using System.IO.Compression;
using System.Security.Cryptography;
namespace Kvn.Services.Updates;

/// Stages the files that CHANGE (owner 2026-12-21: «нормальное обновление», «без удаления всей папки»; `docs/design/install-update-1.0.md`): every file the new version adds or replaces is written into `update\files\<path>`, from a neighbour, by HTTP ranges
/// out of the release's pack, or copied from another installed name, and checked against the size and SHA-256 of the SIGNED list the moment it is written; the address and the server are not trusted, only the hashes are. Files that stay the same are
/// not touched at all (no copy, no link), so nothing in `update\` is ever held by the running app. A retry keeps every file already there and right; a file there that the new plan does not want is deleted by its name. The result is the plan the
/// launcher applies (`AppSwap.StagedPlan`): add, replace, remove.
public sealed class PackFetcher(HttpClient http, Func<string, bool>? isTrustedUrl = null)
{
    public const int MaxGap = 256 * 1024, Retries = 3;
    /// Other copies of the program that may hold files by their hash (the sharing of update files): asked first, with the existing `ShareClient`. What they give is checked against the signed list like anything else, so a neighbour cannot hand out a wrong file.
    public IReadOnlyList<Kvn.Services.Sharing.Neighbour> Neighbours { get; set; } = Array.Empty<Kvn.Services.Sharing.Neighbour>();
    /// Where the neighbours' files wait (`ready\<sha256>`) before they are moved into the staging folder.
    public string? WorkDirectory { get; set; }
    /// How many files and bytes came from neighbours in the last staging.
    public Kvn.Services.Sharing.ShareClient.PrefillResult FromNeighbours { get; private set; } = new();
    /// Why neighbours did not give files (a short text each: absent, mismatch, a transport error); for the log.
    public List<string> NeighbourNotes { get; } = new();
    /// How long a neighbour may stay silent before it counts as stuck. The sharing client's default (3 s) suits one small file; a build of hundreds of files meets a cold disk and a busy Wi-Fi, so the staging is more patient.
    public TimeSpan NeighbourTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// How long the release host may be silent (headers or the next bytes) before the request counts as dead.
    public TimeSpan StallLimit { get; set; } = StallGuard.Limit;

    /// One request: files `[first..last]` of the sorted list of the missing ones, as one byte range of the pack.
    public sealed record Range(long From, long To, IReadOnlyList<FileEntry> Files);

    /// Neighbouring files in the pack share one request when the gap between them is small: a hundred small DLLs are one range, not a hundred requests.
    public static IReadOnlyList<Range> Ranges(IEnumerable<FileEntry> files, int maxGap = MaxGap)
    {
        var result = new List<Range>(); List<FileEntry>? cur = null; long from = 0, to = 0;
        foreach (var f in files.Where(f => f.ZSize > 0).OrderBy(f => f.Offset))
        {
            if (cur is not null && f.Offset - to <= maxGap) { cur.Add(f); to = f.Offset + f.ZSize; continue; }
            if (cur is not null) result.Add(new Range(from, to - 1, cur));
            cur = new List<FileEntry> { f }; from = f.Offset; to = f.Offset + f.ZSize;
        }
        if (cur is not null) result.Add(new Range(from, to - 1, cur)); return result;
    }

    /// Always runs on the thread pool: started from the window's thread (the update page does), the awaits below would bring the hashing back to it and the window froze for as long as it took (3141 ms on the owner's PC, 2026-11-30).
    /// ONE staging per folder at a time (owner's PC 2026-12-02: the update button, a second press and the automatic background staging started within six seconds and worked in the same folder at once). Later callers wait their turn and then find
    /// the files already there and right.
    /// `previous`: the paths of `app\` the installed version owns (its ledger): a path of it that the new list does not have is removed by the apply.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> StageGates = new(StringComparer.OrdinalIgnoreCase);
    public Task<Kvn.Swap.StagedPlan> StageAsync(UpdatePlan plan, Manifest manifest, string packUrl, string installedDir, string filesDir, IReadOnlyCollection<string>? previous = null, IProgress<double>? progress = null, CancellationToken ct = default)
        => Task.Run(async () =>
        {
            var gate = StageGates.GetOrAdd(Path.GetFullPath(filesDir), _ => new SemaphoreSlim(1, 1)); await gate.WaitAsync(ct).ConfigureAwait(false);
            try { return await StageCoreAsync(plan, manifest, packUrl, installedDir, filesDir, previous, progress, ct).ConfigureAwait(false); } finally { gate.Release(); }
        }, CancellationToken.None);

    async Task<Kvn.Swap.StagedPlan> StageCoreAsync(UpdatePlan plan, Manifest manifest, string packUrl, string installedDir, string filesDir, IReadOnlyCollection<string>? previous, IProgress<double>? progress, CancellationToken ct)
    {
        if (manifest.Pack is null) throw new UpdateException("в выпуске нет архива файлов", "feed");
        if (isTrustedUrl is not null && !isTrustedUrl(packUrl)) throw new UpdateException("адрес архива файлов не из списка доверенных", "url");
        Directory.CreateDirectory(filesDir);
        var wantedAll = plan.Reuse.Select(r => r.Entry).Concat(plan.Fetch).ToList(); var wantedByPath = wantedAll.ToDictionary(e => Norm(e.Path), StringComparer.OrdinalIgnoreCase);
        // what is already in the folder: right and wanted stays (a retry resumes), anything else goes, by its name
        var already = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories).ToList())
        {
            var rel = Path.GetRelativePath(filesDir, file);
            if (wantedByPath.TryGetValue(rel, out var e) && Verify(file, e)) { already.Add(rel); continue; }
            if (!Kvn.Swap.OwnFiles.TryDeleteFile(file)) throw new UpdateException($"в папке подготовки обновления занят лишний файл: {rel}", "stage");
        }
        foreach (var d in Directory.EnumerateDirectories(filesDir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList()) Kvn.Swap.OwnFiles.TryRemoveEmptyDir(d);
        Directory.CreateDirectory(filesDir);
        foreach (var (e, from) in plan.Reuse) { var dest = Dest(filesDir, e.Path); if (already.Contains(Norm(e.Path))) continue; Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Copy(Path.Combine(installedDir, Norm(from)), dest, true); if (!Verify(dest, e)) { TryDelete(dest); throw new UpdateException($"файл не сошёлся со списком выпуска: {e.Path}", "hash"); } }
        var fetch = plan.Fetch.Where(e => !already.Contains(Norm(e.Path))).ToList();
        long total = Math.Max(1, fetch.GroupBy(f => f.Sha256).Sum(g => g.First().ZSize)), done = 0; var missing = new List<FileEntry>();
        // files with the same content (a bundle holds several) are fetched once and copied to the other names afterwards
        var wanted = fetch.GroupBy(e => e.Sha256).Select(g => g.First()).ToList(); var copies = fetch.GroupBy(e => e.Sha256).Where(g => g.Count() > 1).SelectMany(g => g.Skip(1).Select(e => (First: g.First(), Copy: e))).ToList();
        var work = WorkDirectory ?? Path.Combine(Path.GetDirectoryName(filesDir)!, "peer-work");
        FromNeighbours = Neighbours.Count > 0 && wanted.Count > 0 ? await Kvn.Services.Sharing.ShareClient.PrefillAsync(wanted.Select(e => new Kvn.Services.Sharing.ShareWant(e)), work, Neighbours, everything: true, timeout: NeighbourTimeout, why: note => { lock (NeighbourNotes) if (NeighbourNotes.Count < 20) NeighbourNotes.Add(note); }, ct: ct) : new();
        foreach (var e in wanted)
        {
            var dest = Dest(filesDir, e.Path); var ready = Path.Combine(work, "ready", e.Sha256);
            if (File.Exists(ready)) { Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Move(ready, dest, true); if (Verify(dest, e)) { done += e.ZSize; progress?.Report((double)done / total); continue; } TryDelete(dest); }
            missing.Add(e);
        }
        if (Directory.Exists(work)) Kvn.Swap.OwnFiles.DeleteTree(work, Path.GetDirectoryName(work)!);
        foreach (var range in Ranges(missing))
        {
            var pending = range.Files.ToList();
            for (int attempt = 1; ; attempt++)
            {
                try { await FetchRangeAsync(packUrl, range, pending, filesDir, n => { done += n; progress?.Report((double)Math.Min(done, total) / total); }, ct); break; }
                catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested && attempt < Retries) { int before = pending.Count; pending = pending.Where(f => !Verify(Dest(filesDir, f.Path), f)).ToList(); if (pending.Count == 0) break; if (pending.Count < before) attempt = 1; await Task.Delay(500 * attempt, ct); }   // the tries are counted from the last file that arrived: a poor network that moves forward is not given up on
            }
        }
        foreach (var (first, copy) in copies) { var to = Dest(filesDir, copy.Path); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(Dest(filesDir, first.Path), to, true); }
        // the second pass: every staged file against the signed list, and nothing else in the folder
        foreach (var e in wantedAll) if (!Verify(Dest(filesDir, e.Path), e)) throw new UpdateException($"файл не сошёлся со списком выпуска: {e.Path}", "hash");
        var extra = Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(filesDir, f)).FirstOrDefault(p => !wantedByPath.ContainsKey(p));
        if (extra is not null) throw new UpdateException($"в папке обновления лишний файл: {extra}", "hash");
        // the operations: what the new list adds or changes, and what the installed version had that the new one does not
        var newPaths = new HashSet<string>(manifest.Files.Select(f => Norm(f.Path)), StringComparer.OrdinalIgnoreCase);
        var prev = (previous is { Count: > 0 } ? previous : PackageInventory.Scan(installedDir).Keys).Select(Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var ops = wantedAll.Select(e => new Kvn.Swap.StagedOp(File.Exists(Path.Combine(installedDir, Norm(e.Path))) ? "replace" : "add", e.Path.Replace('\\', '/')))
            .Concat(prev.Where(p => !newPaths.Contains(p)).Select(p => new Kvn.Swap.StagedOp("remove", p.Replace('\\', '/')))).ToList();
        return new Kvn.Swap.StagedPlan(manifest.Version, ops, manifest.Files.Select(f => f.Path.Replace('\\', '/')).ToList(), prev.Select(p => p.Replace('\\', '/')).ToList());
    }

    static string Norm(string relative) => relative.Replace('/', Path.DirectorySeparatorChar);

    static string Dest(string stageDir, string relative) => Path.Combine(stageDir, relative.Replace('/', Path.DirectorySeparatorChar));

    static bool Verify(string path, FileEntry e)
    {
        try { if (!File.Exists(path) || new FileInfo(path).Length != e.Size) return false; using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)).Equals(e.Sha256, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } }

    async Task FetchRangeAsync(string url, Range range, IReadOnlyList<FileEntry> files, string stageDir, Action<long> advanced, CancellationToken ct)
    {
        var first = files.Min(f => f.Offset); var last = files.Max(f => f.Offset + f.ZSize) - 1;
        using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(first, last);
        using var reply = await StallGuard.SendHeadAsync(http, request, StallLimit, ct);
        if (reply.StatusCode != System.Net.HttpStatusCode.PartialContent && reply.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"HTTP {(int)reply.StatusCode}");
        await using var body = await StallGuard.BodyAsync(reply, StallLimit, ct); long position = reply.StatusCode == System.Net.HttpStatusCode.OK ? 0 : first;   // a server that ignores Range sends the whole pack from the start
        var buffer = new byte[64 * 1024];
        while (position < first) { int n = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, first - position)), ct); if (n == 0) throw new IOException("архив файлов оборвался"); position += n; }
        foreach (var f in files.OrderBy(f => f.Offset))
        {
            while (position < f.Offset) { int n = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, f.Offset - position)), ct); if (n == 0) throw new IOException("архив файлов оборвался"); position += n; }
            var dest = Dest(stageDir, f.Path); Directory.CreateDirectory(Path.GetDirectoryName(dest)!); var part = dest + ".part";
            var slice = new LimitedStream(body, f.ZSize);
            try
            {
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    await using (var output = File.Create(part))
                    {
                        long written = 0;
                        await using (var brotli = new BrotliStream(slice, CompressionMode.Decompress, leaveOpen: true))
                        {
                            int n; while ((n = await brotli.ReadAsync(buffer, ct)) > 0) { written += n; if (written > f.Size) throw new UpdateException($"файл больше, чем сказано в списке: {f.Path}", "size"); sha.AppendData(buffer, 0, n); await output.WriteAsync(buffer.AsMemory(0, n), ct); }
                        }
                        if (written != f.Size) throw new UpdateException($"размер файла не сошёлся со списком: {f.Path}", "size");
                    }
                    if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) throw new UpdateException($"контрольная сумма не сошлась со списком: {f.Path}", "hash");
                }
                await slice.DrainAsync(buffer, ct); File.Move(part, dest, true);
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { TryDelete(part); throw new UpdateException($"архив файлов повреждён на файле {f.Path}", "hash"); }
            catch { TryDelete(part); throw; }
            position += f.ZSize; advanced(f.ZSize);
        }
    }

    /// The next `limit` bytes of a stream, no more: the decompressor must not read into the next file's bytes.
    sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        long _left = limit;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) { if (_left <= 0) return 0; int n = inner.Read(buffer, offset, (int)Math.Min(count, _left)); _left -= n; return n; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { if (_left <= 0) return 0; int n = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _left)], ct); _left -= n; return n; }
        public async Task DrainAsync(byte[] buffer, CancellationToken ct) { while (_left > 0) { int n = await inner.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, _left)), ct); if (n == 0) throw new IOException("архив файлов оборвался"); _left -= n; } }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
