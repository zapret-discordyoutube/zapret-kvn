using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
namespace Kvn.Services.Updates;

/// The release side of the file-level updater: reads the folder `app\` of a built package and writes the pack file (the Brotli-compressed bytes of every file, one after another, in path order) and the list to be signed. The signature is made elsewhere with
/// the owner's key; this class never sees a key. The list is written once and its exact bytes are what the signature covers.
public static class PackBuilder
{
    /// `Compressed` files were compressed now, `FromCache` were taken from the cache (same bytes as before: the cache is keyed by the SHA-256 of the file and the level).
    public sealed record Result(string PackPath, string ManifestPath, int Files, long Bytes, long PackedBytes, int Compressed = 0, int FromCache = 0);

    /// Where compressed files are kept between builds. `KVN_PACK_CACHE` overrides; otherwise a folder under the temp directory.
    public static string DefaultCacheDirectory => Environment.GetEnvironmentVariable("KVN_PACK_CACHE") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "kvn-pack-cache");

    public static Result Build(string appDirectory, string outDirectory, string version, string product, string channel, string keyId, string? installerFile = null, CompressionLevel level = CompressionLevel.SmallestSize, string? cacheDirectory = null)
    {
        Directory.CreateDirectory(outDirectory); cacheDirectory ??= DefaultCacheDirectory; Directory.CreateDirectory(cacheDirectory);
        var files = Directory.EnumerateFiles(appDirectory, "*", SearchOption.AllDirectories).Select(f => (Full: f, Rel: Path.GetRelativePath(appDirectory, f).Replace('\\', '/'))).OrderBy(f => f.Rel, StringComparer.Ordinal).ToList();
        var packName = $"package-{version}.pack"; var packPath = Path.Combine(outDirectory, packName); var levelTag = ((int)level).ToString();
        // 1. every file is hashed and compressed independently, on all cores; a file whose content was compressed before is not compressed again
        var done = new (string Sha, long Size, string CacheFile, long ZSize)[files.Count]; int compressed = 0, cached = 0;
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) }, i =>
        {
            string sha; long size; using (var input = File.OpenRead(files[i].Full)) { size = input.Length; sha = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant(); }
            var cacheFile = Path.Combine(cacheDirectory, $"{sha}.{levelTag}.br");
            if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length > 0) Interlocked.Increment(ref cached);
            else
            {
                var temp = Path.Combine(cacheDirectory, $"{sha}.{levelTag}.{Environment.CurrentManagedThreadId}.{Guid.NewGuid():N}.tmp");
                using (var input = File.OpenRead(files[i].Full)) using (var output = File.Create(temp)) using (var brotli = new BrotliStream(output, level)) input.CopyTo(brotli);
                try { File.Move(temp, cacheFile, overwrite: false); } catch (IOException) { File.Delete(temp); }   // another file with the same content won the race: same bytes
                Interlocked.Increment(ref compressed);
            }
            done[i] = (sha, size, cacheFile, new FileInfo(cacheFile).Length);
        });
        // 2. the pack is the cached files one after another, in path order
        var entries = new List<(string Rel, long Size, string Sha, long ZSize, long Offset)>();
        using (var pack = File.Create(packPath))
            for (int i = 0; i < files.Count; i++)
            {
                long offset = pack.Position; using (var input = File.OpenRead(done[i].CacheFile)) input.CopyTo(pack);
                entries.Add((files[i].Rel, done[i].Size, done[i].Sha, pack.Position - offset, offset));
            }
        var manifestPath = Path.Combine(outDirectory, ReleaseManifest.ManifestName);
        using (var stream = File.Create(manifestPath))
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject(); w.WriteNumber("schema", ReleaseManifest.Schema); w.WriteString("product", product); w.WriteString("channel", channel); w.WriteString("version", version); w.WriteNumber("created", DateTimeOffset.UtcNow.ToUnixTimeSeconds()); w.WriteString("key", keyId);
            w.WriteStartArray("files");
            foreach (var e in entries) { w.WriteStartObject(); w.WriteString("path", e.Rel); w.WriteNumber("size", e.Size); w.WriteString("sha256", e.Sha); w.WriteNumber("zsize", e.ZSize); w.WriteNumber("offset", e.Offset); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteStartObject("pack"); w.WriteString("name", packName); w.WriteNumber("size", new FileInfo(packPath).Length); w.WriteEndObject();
            if (!string.IsNullOrEmpty(installerFile))
            {
                w.WriteStartObject("installer"); w.WriteString("name", Path.GetFileName(installerFile)); w.WriteNumber("size", new FileInfo(installerFile).Length);
                using (var s = File.OpenRead(installerFile)) w.WriteString("sha256", Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant()); w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return new Result(packPath, manifestPath, entries.Count, entries.Sum(e => e.Size), entries.Sum(e => e.ZSize), compressed, cached);
    }
}
