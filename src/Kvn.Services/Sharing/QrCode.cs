using System.IO.Compression;
using System.Text;
namespace Kvn.Services.Sharing;

/// A QR code for a short text (a `socks5://` link of a paired phone): byte mode, error correction level M, versions 1-10 (up to 213 bytes), the mask with the lowest penalty.
/// The app carries no QR library; this follows the public QR specification (ISO/IEC 18004) the way Project Nayuki's reference generator does. The proof is a real decoder reading the picture
/// (`tools/qr_decode_check.py`), not a comparison with this code's own idea of the matrix.
public sealed class QrCode
{
    // Level M, index = version. Codewords of error correction per block and the number of blocks (ISO/IEC 18004 table 9).
    static readonly int[] EccPerBlock = { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    static readonly int[] Blocks = { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
    const int FormatBitsM = 0;
    public const int MaxVersion = 10;

    public int Version { get; }
    public int Size { get; }
    public int Mask { get; private set; }
    readonly bool[,] _dark, _function;

    /// Dark module at column `x`, row `y`.
    public bool this[int x, int y] => _dark[y, x];

    QrCode(int version)
    {
        Version = version; Size = version * 4 + 17; _dark = new bool[Size, Size]; _function = new bool[Size, Size];
    }

    /// The code for `text` (UTF-8). Throws ArgumentException when it does not fit into version 10.
    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        for (int v = 1; v <= MaxVersion; v++)
        {
            int countBits = v <= 9 ? 8 : 16, capacityBits = DataCodewords(v) * 8;
            if (4 + countBits + data.Length * 8 > capacityBits) continue;
            var bits = new List<bool>();
            void Append(int value, int length) { for (int i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
            Append(0b0100, 4); Append(data.Length, countBits); foreach (var b in data) Append(b, 8);
            Append(0, Math.Min(4, capacityBits - bits.Count));
            Append(0, (8 - bits.Count % 8) % 8);
            for (int pad = 0xEC; bits.Count < capacityBits; pad ^= 0xEC ^ 0x11) Append(pad, 8);
            var codewords = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            var qr = new QrCode(v); qr.Build(qr.AddEccAndInterleave(codewords)); return qr;
        }
        throw new ArgumentException("Текст слишком длинный для QR-кода");
    }

    static int RawDataModules(int v)
    {
        int result = (16 * v + 128) * v + 64;
        if (v >= 2) { int align = v / 7 + 2; result -= (25 * align - 10) * align - 55; if (v >= 7) result -= 36; }
        return result;
    }

    static int DataCodewords(int v) => RawDataModules(v) / 8 - EccPerBlock[v] * Blocks[v];

    byte[] AddEccAndInterleave(byte[] data)
    {
        int numBlocks = Blocks[Version], eccLen = EccPerBlock[Version], raw = RawDataModules(Version) / 8, numShort = numBlocks - raw % numBlocks, shortLen = raw / numBlocks;
        var divisor = ReedSolomonDivisor(eccLen); var blocks = new List<byte[]>(); int k = 0;
        for (int i = 0; i < numBlocks; i++)
        {
            int datLen = shortLen - eccLen + (i < numShort ? 0 : 1); var dat = data.AsSpan(k, datLen).ToArray(); k += datLen;
            var ecc = ReedSolomonRemainder(dat, divisor); var block = new byte[shortLen + 1];
            dat.CopyTo(block, 0); ecc.CopyTo(block, i < numShort ? datLen + 1 : datLen);   // a short block leaves one empty place so the interleaving below lines the blocks up
            blocks.Add(block);
        }
        var result = new List<byte>(raw);
        for (int i = 0; i < blocks[0].Length; i++)
            for (int j = 0; j < blocks.Count; j++)
                if (i != shortLen - eccLen || j >= numShort) result.Add(blocks[j][i]);
        return result.ToArray();
    }

    static byte Multiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--) { z = (z << 1) ^ ((z >> 7) * 0x11D); z ^= ((y >> i) & 1) * x; }
        return (byte)z;
    }

    static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree]; result[degree - 1] = 1; int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++) { result[j] = Multiply(result[j], root); if (j + 1 < degree) result[j] ^= result[j + 1]; }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            int factor = b ^ result[0]; Array.Copy(result, 1, result, 0, result.Length - 1); result[^1] = 0;
            for (int i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    void SetFunction(int x, int y, bool dark) { _dark[y, x] = dark; _function[y, x] = true; }

    void Build(byte[] codewords)
    {
        for (int i = 0; i < Size; i++) { SetFunction(6, i, i % 2 == 0); SetFunction(i, 6, i % 2 == 0); }
        DrawFinder(3, 3); DrawFinder(Size - 4, 3); DrawFinder(3, Size - 4);
        var align = AlignmentPositions(); int n = align.Length;
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++)
            if (!(i == 0 && j == 0 || i == 0 && j == n - 1 || i == n - 1 && j == 0)) DrawAlignment(align[i], align[j]);
        DrawFormatBits(0); DrawVersion();
        DrawCodewords(codewords);
        int best = 0; long bestPenalty = long.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask); DrawFormatBits(mask); long penalty = Penalty(); if (penalty < bestPenalty) { best = mask; bestPenalty = penalty; } ApplyMask(mask);
        }
        Mask = best; ApplyMask(best); DrawFormatBits(best);
    }

    void DrawFinder(int x, int y)
    {
        for (int dy = -4; dy <= 4; dy++) for (int dx = -4; dx <= 4; dx++)
        {
            int dist = Math.Max(Math.Abs(dx), Math.Abs(dy)), xx = x + dx, yy = y + dy;
            if (xx >= 0 && xx < Size && yy >= 0 && yy < Size) SetFunction(xx, yy, dist != 2 && dist != 4);
        }
    }

    void DrawAlignment(int x, int y)
    {
        for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++) SetFunction(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    int[] AlignmentPositions()
    {
        if (Version == 1) return Array.Empty<int>();
        int count = Version / 7 + 2, step = (Version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var result = new int[count]; result[0] = 6;
        for (int i = 0; i < count - 1; i++) result[count - 1 - i] = Size - 7 - i * step;
        return result;
    }

    static bool Bit(int value, int i) => ((value >> i) & 1) != 0;

    void DrawFormatBits(int mask)
    {
        int data = FormatBitsM << 3 | mask, rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = (data << 10 | rem) ^ 0x5412;
        for (int i = 0; i <= 5; i++) SetFunction(8, i, Bit(bits, i));
        SetFunction(8, 7, Bit(bits, 6)); SetFunction(8, 8, Bit(bits, 7)); SetFunction(7, 8, Bit(bits, 8));
        for (int i = 9; i < 15; i++) SetFunction(14 - i, 8, Bit(bits, i));
        for (int i = 0; i < 8; i++) SetFunction(Size - 1 - i, 8, Bit(bits, i));
        for (int i = 8; i < 15; i++) SetFunction(8, Size - 15 + i, Bit(bits, i));
        SetFunction(8, Size - 8, true);
    }

    void DrawVersion()
    {
        if (Version < 7) return;
        int rem = Version;
        for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        int bits = Version << 12 | rem;
        for (int i = 0; i < 18; i++) { bool bit = Bit(bits, i); int a = Size - 11 + i % 3, b = i / 3; SetFunction(a, b, bit); SetFunction(b, a, bit); }
    }

    void DrawCodewords(byte[] data)
    {
        int i = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < Size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j; bool upward = ((right + 1) & 2) == 0; int y = upward ? Size - 1 - vert : vert;
                    if (!_function[y, x] && i < data.Length * 8) { _dark[y, x] = Bit(data[i >> 3], 7 - (i & 7)); i++; }
                }
        }
    }

    void ApplyMask(int mask)
    {
        for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++)
        {
            if (_function[y, x]) continue;
            bool invert = mask switch
            {
                0 => (x + y) % 2 == 0, 1 => y % 2 == 0, 2 => x % 3 == 0, 3 => (x + y) % 3 == 0, 4 => (x / 3 + y / 2) % 2 == 0,
                5 => x * y % 2 + x * y % 3 == 0, 6 => (x * y % 2 + x * y % 3) % 2 == 0, _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
            };
            if (invert) _dark[y, x] = !_dark[y, x];
        }
    }

    /// The spec's penalty rules 1 (runs of five or more), 2 (2x2 blocks) and 4 (dark/light balance). Rule 3 (finder-like patterns) is left out: any mask is a valid code, the penalty only picks the easiest one to read.
    long Penalty()
    {
        long result = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int a = 0; a < Size; a++)
            {
                int run = 1;
                for (int b = 1; b < Size; b++)
                {
                    bool prev = pass == 0 ? _dark[a, b - 1] : _dark[b - 1, a], cur = pass == 0 ? _dark[a, b] : _dark[b, a];
                    if (cur == prev) { run++; if (run == 5) result += 3; else if (run > 5) result++; } else run = 1;
                }
            }
        int dark = 0;
        for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++)
        {
            if (_dark[y, x]) dark++;
            if (x + 1 < Size && y + 1 < Size && _dark[y, x] == _dark[y, x + 1] && _dark[y, x] == _dark[y + 1, x] && _dark[y, x] == _dark[y + 1, x + 1]) result += 3;
        }
        int total = Size * Size, k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        result += Math.Max(k, 0) * 10;
        return result;
    }

    /// A black-on-white grayscale PNG: `scale` pixels per module and the quiet zone of four modules the spec requires.
    public byte[] ToPng(int scale = 8)
    {
        const int Quiet = 4; int side = (Size + Quiet * 2) * scale; var raw = new byte[(side + 1) * side];
        for (int py = 0; py < side; py++)
        {
            raw[py * (side + 1)] = 0;   // filter type None
            int my = py / scale - Quiet;
            for (int px = 0; px < side; px++)
            {
                int mx = px / scale - Quiet; bool dark = mx >= 0 && my >= 0 && mx < Size && my < Size && _dark[my, mx];
                raw[py * (side + 1) + 1 + px] = dark ? (byte)0 : (byte)255;
            }
        }
        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var header = new byte[13]; WriteBigEndian(header, 0, side); WriteBigEndian(header, 4, side); header[8] = 8; header[9] = 0;   // 8-bit grayscale, deflate, no filter, no interlace
        Chunk(png, "IHDR", header);
        using (var compressed = new MemoryStream()) { using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw); Chunk(png, "IDAT", compressed.ToArray()); }
        Chunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    static void WriteBigEndian(byte[] buffer, int offset, int value) { buffer[offset] = (byte)(value >> 24); buffer[offset + 1] = (byte)(value >> 16); buffer[offset + 2] = (byte)(value >> 8); buffer[offset + 3] = (byte)value; }

    static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4]; WriteBigEndian(length, 0, data.Length); output.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type); output.Write(typeBytes); output.Write(data);
        uint crc = Crc32(data, Crc32(typeBytes, 0xFFFFFFFF, finish: false), finish: true);
        var crcBytes = new byte[4]; WriteBigEndian(crcBytes, 0, (int)crc); output.Write(crcBytes);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n => { uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; return c; }).ToArray();

    static uint Crc32(byte[] data, uint crc, bool finish)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return finish ? crc ^ 0xFFFFFFFF : crc;
    }
}
