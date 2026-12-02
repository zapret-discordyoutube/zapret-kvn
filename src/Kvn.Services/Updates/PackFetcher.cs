using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace Kvn.Services.Updates;

/// Builds the folder of the new version beside the running one: kept files are hard-linked (copied when the volume has no links), reused files are copied from their other name, the missing ones come out of the release's pack file by HTTP ranges and are
/// decompressed straight into the staging folder. Every fetched file is checked against the size and SHA-256 of the SIGNED list the moment it is written, and the whole folder is checked once more at the end: the address and the server are not trusted,
/// only the hashes are. Nothing of the running app is touched.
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr security);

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

    /// Always runs on the thread pool. The job clears the old folder, hard-links hundreds of files and hashes the whole new folder again; started from the window's thread (the update page does), the awaits below would bring all of that back to it and the window
    /// froze for as long as it took (3141 ms on the owner's PC, 2026-11-30). `Progress<T>` still reports on the thread that created it.
    /// ONE staging per stage folder at a time (owner's PC 2026-12-02: the update button, a second press and the automatic background staging started within six seconds, and each cleared, linked into and hashed the folder while another did the same: «Access to the path ... is denied»
    /// twice, then a bogus «файл не сошёлся со списком выпуска: Accessibility.dll» and 105 half-built files left behind). Later callers wait their turn and then rebuild from a clean folder.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> StageGates = new(StringComparer.OrdinalIgnoreCase);
    public Task StageAsync(UpdatePlan plan, Manifest manifest, string packUrl, string installedDir, string stageDir, IProgress<double>? progress = null, CancellationToken ct = default)
        => Task.Run(async () =>
        {
            var gate = StageGates.GetOrAdd(Path.GetFullPath(stageDir), _ => new SemaphoreSlim(1, 1)); await gate.WaitAsync(ct).ConfigureAwait(false);
            try { await StageCoreAsync(plan, manifest, packUrl, installedDir, stageDir, progress, ct).ConfigureAwait(false); } finally { gate.Release(); }
        }, CancellationToken.None);

    async Task StageCoreAsync(UpdatePlan plan, Manifest manifest, string packUrl, string installedDir, string stageDir, IProgress<double>? progress, CancellationToken ct)
    {
        if (manifest.Pack is null) throw new UpdateException("в выпуске нет архива файлов", "feed");
        if (isTrustedUrl is not null && !isTrustedUrl(packUrl)) throw new UpdateException("адрес архива файлов не из списка доверенных", "url");
        ClearStage(stageDir, manifest); Directory.CreateDirectory(stageDir);
        foreach (var e in plan.Keep) Link(Path.Combine(installedDir, e.Path), Dest(stageDir, e.Path), e);
        foreach (var (e, from) in plan.Reuse) Link(Path.Combine(installedDir, from), Dest(stageDir, e.Path), e);
        long total = Math.Max(1, plan.FetchBytes), done = 0; var missing = new List<FileEntry>();
        // files with the same content (a bundle holds several) are fetched once and copied to the other names afterwards
        var wanted = plan.Fetch.GroupBy(e => e.Sha256).Select(g => g.First()).ToList(); var copies = plan.Fetch.GroupBy(e => e.Sha256).Where(g => g.Count() > 1).SelectMany(g => g.Skip(1).Select(e => (First: g.First(), Copy: e))).ToList();
        var work = WorkDirectory ?? Path.Combine(Path.GetDirectoryName(stageDir)!, "peer-work");
        FromNeighbours = Neighbours.Count > 0 ? await Kvn.Services.Sharing.ShareClient.PrefillAsync(wanted.Select(e => new Kvn.Services.Sharing.ShareWant(e)), work, Neighbours, everything: true, timeout: NeighbourTimeout, why: note => { lock (NeighbourNotes) if (NeighbourNotes.Count < 20) NeighbourNotes.Add(note); }, ct: ct) : new();
        foreach (var e in wanted)
        {
            var dest = Dest(stageDir, e.Path); var ready = Path.Combine(work, "ready", e.Sha256);
            if (File.Exists(ready)) { Directory.CreateDirectory(Path.GetDirectoryName(dest)!); File.Move(ready, dest, true); if (Verify(dest, e)) { done += e.ZSize; progress?.Report((double)done / total); continue; } TryDelete(dest); }
            missing.Add(e);
        }
        try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (IOException) { }
        foreach (var range in Ranges(missing))
        {
            var pending = range.Files.ToList();
            for (int attempt = 1; ; attempt++)
            {
                try { await FetchRangeAsync(packUrl, range, pending, stageDir, n => { done += n; progress?.Report((double)Math.Min(done, total) / total); }, ct); break; }
                catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested && attempt < Retries) { pending = pending.Where(f => !Verify(Dest(stageDir, f.Path), f)).ToList(); if (pending.Count == 0) break; await Task.Delay(500 * attempt, ct); }
            }
        }
        foreach (var (first, copy) in copies) { var to = Dest(stageDir, copy.Path); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(Dest(stageDir, first.Path), to, true); }
        // the second pass: the whole folder against the signed list, kept files included
        foreach (var e in manifest.Files) if (!Verify(Dest(stageDir, e.Path), e)) throw new UpdateException($"файл не сошёлся со списком выпуска: {e.Path}", "hash");
        var extra = Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(stageDir, f).Replace('\\', '/')).Except(manifest.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (extra is not null) throw new UpdateException($"в папке обновления лишний файл: {extra}", "hash");
    }

    /// An earlier staging holds HARD LINKS to the files of the running app, and a file a process has mapped (a loaded DLL) cannot be deleted through any of its names: «Access to the path 'clrjit.dll' is denied» on the owner's PC (2026-11-29).
    /// So the old folder is moved out of the way (a directory with such links can be renamed) and what cannot be deleted yet is left for the next staging or the next start (`CleanLeftovers`).
    /// Found on the owner's PC 2026-12-02 (`Downloads\Zapret KVN`): after an aborted staging the RENAME was refused too («Access to the path '...\update\stage' is denied»), and no update could be prepared any more. The last resort is to RECONCILE the
    /// folder with the new signed list instead of emptying it: delete what can be deleted, and keep a file that cannot (a link to a loaded file) only when it is already exactly what the new list wants, which is the usual case for a retry of the same target.
    /// A locked file that the new list wants different needs the program to be restarted (the launcher clears a stale folder at the start, when nothing is loaded): the message says so.
    static void ClearStage(string stageDir, Manifest manifest)
    {
        CleanLeftovers(stageDir); if (!Directory.Exists(stageDir)) return;
        try { Directory.Delete(stageDir, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var aside = stageDir + ".old-" + Guid.NewGuid().ToString("N")[..8];
        try { Directory.Move(stageDir, aside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ReconcileStage(stageDir, manifest, e); return; }
        try { Directory.Delete(aside, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void ReconcileStage(string stageDir, Manifest manifest, Exception why)
    {
        var wanted = manifest.Files.ToDictionary(f => f.Path.Replace('/', '\\'), StringComparer.OrdinalIgnoreCase); var stuck = new List<string>();
        foreach (var file in Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories).ToList())
        {
            var relative = Path.GetRelativePath(stageDir, file);
            try { File.Delete(file); continue; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (wanted.TryGetValue(relative, out var entry) && Verify(file, entry)) continue;   // locked, and already what the new list wants: kept
            stuck.Add(relative);
        }
        if (stuck.Count > 0) throw new UpdateException($"папка подготовки обновления занята загруженными файлами ({stuck.Count}, например {stuck[0]}): перезапустите программу и повторите, при запуске папка очистится. Причина: " + why.Message, "stage");
    }

    /// Folders moved aside by `ClearStage` that could not be deleted at the time (their files were loaded by the app that has since closed).
    public static void CleanLeftovers(string stageDir)
    {
        try
        {
            var parent = Path.GetDirectoryName(stageDir); if (parent is null || !Directory.Exists(parent)) return;
            foreach (var d in Directory.EnumerateDirectories(parent, Path.GetFileName(stageDir) + ".old-*")) { try { Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string Dest(string stageDir, string relative) => Path.Combine(stageDir, relative.Replace('/', Path.DirectorySeparatorChar));

    /// A file that is already there and already right (a link kept by `ReconcileStage`, or by an earlier staging of the same target) is left alone: copying onto a hard link of itself would fail or damage the running app's own file.
    static void Link(string source, string dest, FileEntry entry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (File.Exists(dest) && Verify(dest, entry)) return;
        if (!CreateHardLinkW(dest, source, IntPtr.Zero)) File.Copy(source, dest, true);
    }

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
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (reply.StatusCode != System.Net.HttpStatusCode.PartialContent && reply.StatusCode != System.Net.HttpStatusCode.OK) throw new HttpRequestException($"HTTP {(int)reply.StatusCode}");
        await using var body = await reply.Content.ReadAsStreamAsync(ct); long position = reply.StatusCode == System.Net.HttpStatusCode.OK ? 0 : first;   // a server that ignores Range sends the whole pack from the start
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
