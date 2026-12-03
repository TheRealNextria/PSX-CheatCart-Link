namespace XplorerLink;

/// <summary>Turns a PS1 video memory dump (<see cref="XplorerClient.GetVram"/>) into pixels.</summary>
public static class PsxVram
{
    public const int RowBytes = XplorerClient.VramWidth * 2;

    /// <summary>Width of a row read as 24-bit pixels (FMV): 2048 bytes / 3.</summary>
    public const int Width24 = RowBytes / 3;

    /// <summary>
    /// Pixels as 32-bit ARGB (0xFFRRGGBB), row by row.
    /// 15-bit: little endian, red in bits 0-4, green 5-9, blue 10-14, each scaled with &lt;&lt; 3 (as X-Link).
    /// 24-bit: bytes R, G, B; the movie players use it. Swap exchanges red and blue.
    /// </summary>
    public static int[] ToArgb(byte[] vram, bool rgb24, bool swap, out int width, out int height)
    {
        height = XplorerClient.VramHeight;
        width = rgb24 ? Width24 : XplorerClient.VramWidth;
        var px = new int[width * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * RowBytes;
            for (int x = 0; x < width; x++)
            {
                int r, g, b;
                if (rgb24)
                {
                    int o = row + x * 3;
                    r = vram[o]; g = vram[o + 1]; b = vram[o + 2];
                }
                else
                {
                    int v = vram[row + x * 2] | vram[row + x * 2 + 1] << 8;
                    r = (v & 0x1F) << 3; g = (v >> 5 & 0x1F) << 3; b = (v >> 10 & 0x1F) << 3;
                }
                if (swap) (r, b) = (b, r);
                px[y * width + x] = unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
            }
        }
        return px;
    }
}
