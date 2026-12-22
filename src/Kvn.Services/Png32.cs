using System.IO.Compression;
using System.Text;
namespace Kvn.Services;

/// The PNG files this app makes itself: the QR code of a phone (grayscale) and the icon of a program (RGBA).
public static class Png32
{
    /// Rows from the top, 4 bytes a pixel: red, green, blue, alpha.
    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        int row = width * 4; var raw = new byte[(row + 1) * height]; for (int y = 0; y < height; y++) Buffer.BlockCopy(rgba, y * row, raw, y * (row + 1) + 1, row);
        return Write(width, height, 6, raw);
    }

    /// `raw`: the rows as the format wants them, each with its filter byte (0) in front; `colour`: 0 grayscale, 6 RGBA, 8 bits a channel.
    internal static byte[] Write(int width, int height, byte colour, byte[] raw)
    {
        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var header = new byte[13]; WriteBigEndian(header, 0, width); WriteBigEndian(header, 4, height); header[8] = 8; header[9] = colour;   // deflate, no filter, no interlace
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
