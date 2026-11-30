namespace Kvn.Services.Editor;

/// The strip at the right edge of the editor: the whole text drawn tiny, one pixel row per text row (or several text rows per pixel row when the text is taller than the strip), one pixel column per two characters. Pure: it returns the BGRA pixels, the control
/// puts them in a bitmap. The colour of a character is the colour of its token, so the strip shows where the comments, the options and the values are.
public static class Minimap
{
    public const int CharsPerPixel = 2;

    /// How many text rows one pixel row stands for (1 when the whole text fits the strip with `rowPixels` per row).
    public static int RowsPerPixelRow(int rowCount, int height, int rowPixels) => Math.Max(1, (int)Math.Ceiling(rowCount * (double)rowPixels / Math.Max(1, height)));

    /// The pixel row a text row falls on, and back: the control uses them for the position marker and for clicks.
    public static int PixelRowOf(int row, int rowCount, int height, int rowPixels) => Math.Min(height - 1, row * rowPixels / RowsPerPixelRow(rowCount, height, rowPixels));
    public static int RowAt(int pixelY, int rowCount, int height, int rowPixels) => Math.Clamp(pixelY * RowsPerPixelRow(rowCount, height, rowPixels) / rowPixels, 0, Math.Max(0, rowCount - 1));

    /// `lines` are the visible text rows in order; `colorOf(line, column)` the colour (ARGB, 0 = nothing drawn) of a character. A pixel is the strongest colour among the characters it covers.
    public static byte[] Pixels(IReadOnlyList<string> lines, int width, int height, int rowPixels, Func<int, int, uint> colorOf)
    {
        var pixels = new byte[width * height * 4]; if (lines.Count == 0 || width <= 0 || height <= 0) return pixels;
        int per = RowsPerPixelRow(lines.Count, height, rowPixels);
        for (int row = 0; row < lines.Count; row++)
        {
            int y0 = row * rowPixels / per; if (y0 >= height) break; var text = lines[row];
            for (int x = 0; x < width; x++)
            {
                int from = x * CharsPerPixel; if (from >= text.Length) break; uint best = 0;
                for (int c = from; c < Math.Min(text.Length, from + CharsPerPixel); c++) { if (char.IsWhiteSpace(text[c])) continue; var color = colorOf(row, c); if (color != 0) best = color; }
                if (best == 0) continue;
                for (int dy = 0; dy < Math.Max(1, Math.Min(rowPixels, height - y0)) && y0 + dy < height; dy++) { int o = ((y0 + dy) * width + x) * 4; if (per > 1 && pixels[o + 3] != 0) continue; pixels[o] = (byte)best; pixels[o + 1] = (byte)(best >> 8); pixels[o + 2] = (byte)(best >> 16); pixels[o + 3] = (byte)(best >> 24); }
            }
        }
        return pixels;
    }
}
