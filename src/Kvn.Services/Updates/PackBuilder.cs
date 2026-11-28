using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
namespace Kvn.Services.Updates;

/// The release side of the file-level updater: reads the folder `app\` of a built package and writes the pack file (the Brotli-compressed bytes of every file, one after another, in path order) and the list to be signed. The signature is made elsewhere with
/// the owner's key; this class never sees a key. The list is written once and its exact bytes are what the signature covers.
public static class PackBuilder
{
    public sealed record Result(string PackPath, string ManifestPath, int Files, long Bytes, long PackedBytes);

    public static Result Build(string appDirectory, string outDirectory, string version, string product, string channel, string keyId, string? installerFile = null, CompressionLevel level = CompressionLevel.SmallestSize)
    {
        Directory.CreateDirectory(outDirectory);
        var files = Directory.EnumerateFiles(appDirectory, "*", SearchOption.AllDirectories).Select(f => (Full: f, Rel: Path.GetRelativePath(appDirectory, f).Replace('\\', '/'))).OrderBy(f => f.Rel, StringComparer.Ordinal).ToList();
        var packName = $"package-{version}.pack"; var packPath = Path.Combine(outDirectory, packName);
        var entries = new List<(string Rel, long Size, string Sha, long ZSize, long Offset)>();
        using (var pack = File.Create(packPath))
            foreach (var (full, rel) in files)
            {
                long offset = pack.Position, size; string sha;
                using (var input = File.OpenRead(full))
                {
                    size = input.Length; using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    using (var brotli = new BrotliStream(pack, level, leaveOpen: true))
                    { var buffer = new byte[1 << 16]; int n; while ((n = input.Read(buffer)) > 0) { hash.AppendData(buffer, 0, n); brotli.Write(buffer, 0, n); } }
                    sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                }
                entries.Add((rel, size, sha, pack.Position - offset, offset));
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
        return new Result(packPath, manifestPath, entries.Count, entries.Sum(e => e.Size), entries.Sum(e => e.ZSize));
    }
}
