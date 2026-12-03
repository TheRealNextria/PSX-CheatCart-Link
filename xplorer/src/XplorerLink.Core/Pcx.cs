namespace XplorerLink;

/// <summary>Reads a PCX image (RLE; 1, 2, 4 or 8 bit with a palette, or 8 bit x 3 planes for 24 bit).</summary>
public static class Pcx
{
    /// <summary>Decodes to 32-bit ARGB pixels (rows top down).</summary>
    public static int[] ToArgb(byte[] f, out int width, out int height)
    {
        if (f.Length < 128 || f[0] != 0x0A) throw new InvalidDataException("Not a PCX file (no 0Ah at the start).");
        int bpp = f[3];
        int x0 = f[4] | f[5] << 8, y0 = f[6] | f[7] << 8, x1 = f[8] | f[9] << 8, y1 = f[10] | f[11] << 8;
        int planes = f[65], bpl = f[66] | f[67] << 8;
        width = x1 - x0 + 1; height = y1 - y0 + 1;
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || planes < 1 || planes > 4 || bpl <= 0)
            throw new InvalidDataException($"PCX header not supported ({width}x{height}, {planes} planes, {bpp} bit).");

        // RLE decode all rows
        int lineBytes = bpl * planes;
        var raw = new byte[lineBytes * height];
        int src = 128, dst = 0;
        bool compressed = f[2] == 1;
        while (dst < raw.Length && src < f.Length)
        {
            byte c = f[src++];
            if (compressed && (c & 0xC0) == 0xC0)
            {
                int run = c & 0x3F;
                if (src >= f.Length) break;
                byte v = f[src++];
                for (int i = 0; i < run && dst < raw.Length; i++) raw[dst++] = v;
            }
            else raw[dst++] = c;
        }

        // palette: 256 colours after a 0Ch at the end (8 bit), else 16 colours in the header
        var pal = new int[256];
        if (bpp == 8 && planes == 1 && f.Length >= 769 && f[^769] == 0x0C)
            for (int i = 0; i < 256; i++)
                pal[i] = Rgb(f[f.Length - 768 + i * 3], f[f.Length - 767 + i * 3], f[f.Length - 766 + i * 3]);
        else if (bpp == 8 && planes == 1)
            for (int i = 0; i < 256; i++) pal[i] = Rgb((byte)i, (byte)i, (byte)i);
        else
            for (int i = 0; i < 16; i++) pal[i] = Rgb(f[16 + i * 3], f[17 + i * 3], f[18 + i * 3]);

        var px = new int[width * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * lineBytes;
            for (int x = 0; x < width; x++)
            {
                int argb;
                if (bpp == 8 && planes >= 3)
                    argb = Rgb(raw[row + x], raw[row + bpl + x], raw[row + 2 * bpl + x]);
                else if (bpp == 8)
                    argb = pal[raw[row + x]];
                else
                {
                    // bit planes: index = bits from each plane
                    int idx = 0;
                    for (int p = 0; p < planes; p++)
                    {
                        int bit = x * bpp;
                        int v = (raw[row + p * bpl + bit / 8] >> (8 - bpp - bit % 8)) & ((1 << bpp) - 1);
                        idx |= v << (p * bpp);
                    }
                    argb = pal[idx & 0xFF];
                }
                px[y * width + x] = argb;
            }
        }
        return px;
    }

    private static int Rgb(byte r, byte g, byte b) => unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
}
