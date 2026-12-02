using System.Security.Cryptography;
namespace Kvn.Services.Updates;

public sealed record InstalledFile(long Size, string Sha256);

/// What an update has to do, worked out from the signed list and what is on disk. Pure data, no I/O: `Keep` files are already right where they are, `Reuse` files are right but under another installed name, `Fetch` files must be downloaded
/// (`FetchBytes` is what travels, the Brotli size, counting identical contents once), the rest of the old folder is simply not carried over. `UseInstaller` says the whole installer is the cheaper or the only way (and why).
public sealed record UpdatePlan(IReadOnlyList<FileEntry> Keep, IReadOnlyList<(FileEntry Entry, string From)> Reuse, IReadOnlyList<FileEntry> Fetch, long FetchBytes, long PackBytes, bool UseInstaller, string Reason)
{
    /// Above this share of the whole pack the installer wins: one stream, one check, no staging. The two are within a few percent of each other there.
    public const double InstallerShare = 0.7;

    public static UpdatePlan Make(Manifest manifest, IReadOnlyDictionary<string, InstalledFile> installed)
    {
        var byPath = new Dictionary<string, InstalledFile>(installed, StringComparer.OrdinalIgnoreCase); var bySha = new Dictionary<string, string>();
        foreach (var (path, f) in byPath.OrderBy(k => k.Key, StringComparer.Ordinal)) bySha.TryAdd(f.Sha256, path);
        var keep = new List<FileEntry>(); var reuse = new List<(FileEntry, string)>(); var fetch = new List<FileEntry>();
        foreach (var e in manifest.Files)
        {
            if (byPath.TryGetValue(e.Path, out var here) && here.Size == e.Size && here.Sha256.Equals(e.Sha256, StringComparison.OrdinalIgnoreCase)) keep.Add(e);
            else if (bySha.TryGetValue(e.Sha256, out var other)) reuse.Add((e, other));
            else fetch.Add(e);
        }
        long pack = manifest.Files.Sum(f => f.ZSize), fetchBytes = fetch.GroupBy(f => f.Sha256).Sum(g => g.First().ZSize);   // files with the same content travel once
        if (manifest.Pack is null) return new UpdatePlan(keep, reuse, fetch, fetchBytes, pack, true, "в выпуске нет архива файлов");
        if (fetch.Count == 0) return new UpdatePlan(keep, reuse, fetch, 0, pack, false, "все файлы уже на месте");
        if (manifest.Installer is not null && pack > 0 && fetchBytes > InstallerShare * pack) return new UpdatePlan(keep, reuse, fetch, fetchBytes, pack, true, "изменилась большая часть файлов");
        return new UpdatePlan(keep, reuse, fetch, fetchBytes, pack, false, "по файлам");
    }
}

/// The hashes of the files of an installed folder (`app\`), by relative path with `/`. All cores hash at once, and a file whose size and modification time have not changed since the last scan is not read again (the checksums are kept in `cache`):
/// the first check of an installation hashes about 500 MB, every later one reads nothing but the directory.
public static class PackageInventory
{
    public static IReadOnlyDictionary<string, InstalledFile> Scan(string directory, Kvn.Services.Sharing.HashCache? cache = null)
    {
        var result = new System.Collections.Concurrent.ConcurrentDictionary<string, InstalledFile>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory)) return result;
        // the biggest files first: they decide how long the scan takes, so they must not start last
        var files = new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).OrderByDescending(f => f.Length).ToList();
        // A background check must not take the machine: a quarter of the cores (at least one, at most three) — the first scan after an update reads ~500 MB, and on all cores it was a visible burst of CPU a minute after the start
        int cores = Math.Clamp(Environment.ProcessorCount / 4, 1, 3); using var span = Kvn.Domain.Tracing.Timed("обновление", $"сверка файлов программы ({files.Count} файлов, {files.Sum(f => f.Length) / 1048576} МБ, потоков {cores})", detailMs: 0, slowMs: 20000);
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = cores }, file =>
        {
            try
            {
                string? sha;
                if (cache is not null) sha = cache.Sha256(file.FullName);
                else { using var s = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan); sha = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
                if (sha is not null) result[Path.GetRelativePath(directory, file.FullName).Replace('\\', '/')] = new InstalledFile(file.Length, sha);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        cache?.SaveIfDirty(); return result;
    }
}
