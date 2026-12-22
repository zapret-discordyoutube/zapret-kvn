using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Kvn.Swap;

/// The installer's payload (owner 2026-12-21: «размер пакета жирный», 2026-12-22: «продолжим дальше уменьшать»): a list of the files (path, size, SHA-256), then all of them as ONE compressed stream (.xz: x86 filter + LZMA2,
/// XzReader). One stream finds what the files have in common, which a file compressed alone cannot: the 1.0.4 package (329 MB) is 95 MB as a file-by-file Brotli pack and 81 MB this way. The installer always reads everything, so
/// it loses nothing; the update pack (PackBuilder) stays file by file, because a client fetches only the files that changed. Every file is checked against its SHA-256 as it is laid.
public static class PayloadPack
{
    static readonly byte[] Magic = "KVNP2\n"u8.ToArray();
    public sealed record Entry(string Path, long Size, string Sha256);
    internal sealed record HeaderDoc(int Schema, long Bytes, List<Entry> Files);

    /// 7-Zip makes the stream (build machine only; the core bundle needs it there as well): KVN_7Z, or the usual place.
    public static string SevenZip => Environment.GetEnvironmentVariable("KVN_7Z") is { Length: > 0 } z ? z : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");

    /// Packs `folder` (the package root; `skip`: top folders left out, e.g. the portable `data`) into `output`. The files stand by their kind, then name: like next to like is what the dictionary (128 MB; 64 costs 2 MB more, 256 saves 1 MB) can reach.
    public static (int Files, long Bytes) Write(string folder, Stream output, IEnumerable<string>? skip = null)
    {
        var root = Path.GetFullPath(folder); var skipped = new HashSet<string>(skip ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var rels = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(r => !skipped.Contains(r.Split('/')[0]))
            .OrderBy(r => Path.GetExtension(r).ToLowerInvariant(), StringComparer.Ordinal).ThenBy(r => r, StringComparer.Ordinal).ToList();
        string Full(string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        var list = new Entry[rels.Count];
        Parallel.For(0, rels.Count, i => { using var s = File.OpenRead(Full(rels[i])); list[i] = new Entry(rels[i], s.Length, Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant()); });
        var head = JsonSerializer.SerializeToUtf8Bytes(new HeaderDoc(2, list.Sum(e => e.Size), list.ToList()), PayloadJson.Default.HeaderDoc);
        output.Write(Magic); Span<byte> len = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(len, head.Length); output.Write(len); output.Write(head);

        if (!File.Exists(SevenZip)) throw new FileNotFoundException("7-Zip is needed to make the installer payload (KVN_7Z names it)", SevenZip);
        var temp = Path.Combine(Path.GetTempPath(), $"kvn-payload-{Guid.NewGuid():N}.xz");
        try
        {
            using (var p = Process.Start(new ProcessStartInfo(SevenZip, ["a", "-txz", "-mx=9", "-mf=BCJ", "-m0=LZMA2:d=128m:fb=273", "-ms=on", "-mmt=2", "-bso0", "-bsp0", "-sipayload", temp]) { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })!)
            {
                using (var to = p.StandardInput.BaseStream) foreach (var rel in rels) { using var f = File.OpenRead(Full(rel)); f.CopyTo(to); }
                p.WaitForExit(); if (p.ExitCode != 0) throw new InvalidOperationException($"7-Zip ended with {p.ExitCode}");
            }
            using var made = File.OpenRead(temp); made.CopyTo(output);
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
        return (list.Length, list.Sum(e => e.Size));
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
            using var all = new XzReader(packed);
            foreach (var e in head.Files)
            {
                var slice = new Slice(all, e.Size); var stamp = DateTime.Now;
                yield return new PayloadInstall.PayloadFile(e.Path, e.Size, stamp, () => slice, e.Sha256);
                slice.Drain();   // a file the installer left unread (the same one is there already) is unpacked and dropped: the next one starts after it
            }
        }
        return (head.Files.Select(f => f.Path).ToList(), head.Bytes, Rest());
    }

    /// Only the list and the total (the installer's free-space check), without reading the files.
    public static (int Files, long Bytes) Peek(Stream packed) { try { var h = ReadHeader(packed); return (h.Files.Count, h.Bytes); } catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException) { return (0, 0); } }

    /// The next `limit` bytes of the unpacked stream: one file.
    sealed class Slice(Stream inner, long limit) : Stream
    {
        readonly long _length = limit; long _left = limit;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => _length; public override long Position { get => _length - _left; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) { if (_left <= 0 || buffer.Length == 0) return 0; int n = inner.Read(buffer[..(int)Math.Min(buffer.Length, _left)]); if (n == 0) throw new EndOfStreamException("the payload is cut short"); _left -= n; return n; }
        public void Drain() { if (_left <= 0) return; var b = new byte[1 << 16]; while (_left > 0) ReadExactly(b, 0, (int)Math.Min(b.Length, _left)); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}

/// The list is read and written by generated code: the installer is trimmed and the launcher is native, where reflection over these records would find nothing.
[JsonSerializable(typeof(PayloadPack.HeaderDoc))]
sealed partial class PayloadJson : JsonSerializerContext;
