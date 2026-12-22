using System.Runtime.InteropServices;
using Kvn.Services;
namespace Kvn.Core;

/// The icon of a program read from the program FILE itself (its icon resource), as PNG bytes. Until 1.0.3 the picture came from the shell (`StorageFile.GetThumbnailAsync`): the shell may load extensions of other programs
/// into our process, and one that fails takes the whole program with it, past every handler. `PrivateExtractIcons` only reads the file.
public static partial class ExeIcon
{
    [LibraryImport("user32.dll", EntryPoint = "PrivateExtractIconsW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PrivateExtractIcons(string file, int index, int width, int height, out nint icon, out uint id, uint count, uint flags);
    [LibraryImport("user32.dll")] private static partial int DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] private static partial int GetIconInfo(nint icon, out IconInfo info);
    [LibraryImport("gdi32.dll")] private static partial int DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapHeader header, uint usage);
    [StructLayout(LayoutKind.Sequential)] struct IconInfo { public int IsIcon, X, Y; public nint Mask, Color; }
    /// BITMAPINFOHEADER with room for the colour table of a monochrome mask (GetDIBits may write it).
    [StructLayout(LayoutKind.Sequential)] struct BitmapHeader { public uint Size; public int Width, Height; public ushort Planes, Bits; public uint Compression, ImageSize; public int Xppm, Yppm; public uint Used, Important, C0, C1, C2, C3; }

    /// Null: no such file, or it has no icon.
    public static byte[]? Png(string path, int size = 64)
    {
        if (path.Length >= 260 || !File.Exists(path)) return null;   // the call takes MAX_PATH characters
        uint n = PrivateExtractIcons(path, 0, size, size, out var icon, out _, 1, 0); if (n is 0 or uint.MaxValue || icon == 0) return null;
        try
        {
            if (GetIconInfo(icon, out var info) == 0) return null;
            try
            {
                if (info.Color == 0) return null;   // a black-and-white icon of the last century: the letter tile is better
                var bgra = Bits(info.Color, size); if (bgra is null) return null;
                bool alpha = false; for (int i = 3; i < bgra.Length && !alpha; i += 4) alpha = bgra[i] != 0;
                if (!alpha) { var mask = info.Mask == 0 ? null : Bits(info.Mask, size); for (int i = 0; i < bgra.Length; i += 4) bgra[i + 3] = mask is not null && mask[i] != 0 ? (byte)0 : (byte)255; }   // an old icon without an alpha channel: the mask says what is seen
                for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
                return Png32.Encode(size, size, bgra);
            }
            finally { if (info.Color != 0) DeleteObject(info.Color); if (info.Mask != 0) DeleteObject(info.Mask); }
        }
        finally { DestroyIcon(icon); }
    }

    static byte[]? Bits(nint bitmap, int size)
    {
        var dc = CreateCompatibleDC(0); if (dc == 0) return null;
        try { var h = new BitmapHeader { Size = 40, Width = size, Height = -size, Planes = 1, Bits = 32 }; var bits = new byte[size * size * 4]; return GetDIBits(dc, bitmap, 0, (uint)size, bits, ref h, 0) == size ? bits : null; } finally { DeleteDC(dc); }
    }
}
