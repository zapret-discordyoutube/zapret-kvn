using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Kvn.Swap;

/// The installer's payload (owner 2026-12-21: «размер пакета жирный», «сделай сжатие»): the same form as the update pack — every file compressed alone with Brotli at its smallest setting, one after another —
/// behind a list of the files (path, size, SHA-256, compressed size). Measured on the 1.0.1 build (642 MB of files): the zip of the 0.9/1.0 installers was ~247 MB; one Brotli stream over a tar was 191 MB at quality 7
/// (76 s), 188 MB at 9 (6 min), 177 MB at 10 (11 min); the per-file form at 11 is ~179 MB and costs almost nothing per release, because a file's compressed bytes are kept by its SHA-256 in the SAME cache as the update
/// pack (`KVN_PACK_CACHE`, names `<sha>.3.br` like PackBuilder): only files that changed are compressed again. Every file is checked against its SHA-256 as it is laid.
public static class PayloadPack
{
    static readonly byte[] Magic = "KVNP1\n"u8.ToArray();
    public sealed record Entry(string Path, long Size, string Sha256, long ZSize);
    internal sealed record HeaderDoc(int Schema, long Bytes, List<Entry> Files);
    const string LevelTag = "3";   // ((int)CompressionLevel.SmallestSize): the cache key PackBuilder uses

    public static string CacheDirectory => Environment.GetEnvironmentVariable("KVN_PACK_CACHE") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "kvn-pack-cache");

    /// Packs `folder` (the package root; `skip`: top folders left out, e.g. the portable `data`) into `output`.
    public static (int Files, long Bytes, int Compressed) Write(string folder, Stream output, IEnumerable<string>? skip = null)
    {
        var root = Path.GetFullPath(folder); var skipped = new HashSet<string>(skip ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase); var cache = CacheDirectory; Directory.CreateDirectory(cache);
        var rels = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(r => !skipped.Contains(r.Split('/')[0])).OrderBy(r => r, StringComparer.Ordinal).ToList();
        var done = new (Entry E, string Blob)[rels.Count]; int compressed = 0;
        Parallel.For(0, rels.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) }, i =>
        {
            var full = Path.Combine(root, rels[i].Replace('/', Path.DirectorySeparatorChar)); string sha; long size;
            using (var s = File.OpenRead(full)) { size = s.Length; sha = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
            var blob = Path.Combine(cache, $"{sha}.{LevelTag}.br");
            if (!(File.Exists(blob) && new FileInfo(blob).Length > 0))
            {
                var temp = blob + $".{Guid.NewGuid():N}.tmp";
                using (var input = File.OpenRead(full)) using (var o = File.Create(temp)) using (var br = new BrotliStream(o, CompressionLevel.SmallestSize)) input.CopyTo(br);
                try { File.Move(temp, blob, overwrite: false); } catch (IOException) { File.Delete(temp); }
                Interlocked.Increment(ref compressed);
            }
            done[i] = (new Entry(rels[i], size, sha, new FileInfo(blob).Length), blob);
        });
        var head = JsonSerializer.SerializeToUtf8Bytes(new HeaderDoc(1, done.Sum(d => d.E.Size), done.Select(d => d.E).ToList()), PayloadJson.Default.HeaderDoc);
        output.Write(Magic); Span<byte> len = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(len, head.Length); output.Write(len); output.Write(head);
        foreach (var (_, blob) in done) using (var b = File.OpenRead(blob)) b.CopyTo(output);
        return (done.Length, done.Sum(d => d.E.Size), compressed);
    }

    static HeaderDoc ReadHeader(Stream packed)
    {
        var magic = new byte[Magic.Length]; packed.ReadExactly(magic); if (!magic.AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("not a Zapret KVN payload");
        var len = new byte[8]; packed.ReadExactly(len); long n = BinaryPrimitives.ReadInt64LittleEndian(len); if (n is <= 0 or > 64 * 1024 * 1024) throw new InvalidDataException("the payload list is damaged");
        var head = new byte[n]; packed.ReadExactly(head);
        return JsonSerializer.Deserialize(head, PayloadJson.Default.HeaderDoc) ?? throw new InvalidDataException("the payload list is unreadable");
    }

    /// The list and total, and the files after it (each streamed once, in order, and checked against its SHA-256).
    public static (IReadOnlyList<string> Names, long Bytes, IEnumerable<PayloadInstall.PayloadFile> Files) Read(Stream packed)
    {
        var head = ReadHeader(packed);
        IEnumerable<PayloadInstall.PayloadFile> Rest()
        {
            foreach (var e in head.Files)
            {
                var slice = new Slice(packed, e.ZSize); var stamp = DateTime.Now;
                yield return new PayloadInstall.PayloadFile(e.Path, e.Size, stamp, () => new BrotliStream(slice, CompressionMode.Decompress, leaveOpen: true), e.Sha256);
                slice.Drain();   // a file the installer left unread (not wanted) is skipped to the next one
            }
        }
        return (head.Files.Select(f => f.Path).ToList(), head.Bytes, Rest());
    }

    /// Only the list and the total (the installer's free-space check), without reading the files.
    public static (int Files, long Bytes) Peek(Stream packed) { try { var h = ReadHeader(packed); return (h.Files.Count, h.Bytes); } catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException) { return (0, 0); } }

    /// The next `limit` bytes of the payload: one file's compressed bytes.
    sealed class Slice(Stream inner, long limit) : Stream
    {
        long _left = limit;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => limit; public override long Position { get => limit - _left; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) { if (_left <= 0) return 0; int n = inner.Read(buffer[..(int)Math.Min(buffer.Length, _left)]); if (n == 0) throw new EndOfStreamException("the payload is cut short"); _left -= n; return n; }
        public void Drain() { var b = new byte[1 << 16]; while (_left > 0) Read(b); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}

/// The list is read and written by generated code: the installer is trimmed and the launcher is native, where reflection over these records would find nothing.
[JsonSerializable(typeof(PayloadPack.HeaderDoc))]
sealed partial class PayloadJson : JsonSerializerContext;
