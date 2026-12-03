namespace SharkLink.App;

/// <summary>Writes the badge (<see cref="Theme.PaintEmblem"/>) as a multi-size .ico (PNG entries).</summary>
internal static class IconMaker
{
    public static void Save(string path)
    {
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        var images = new List<byte[]>();
        foreach (var size in sizes)
        {
            using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                // small sizes: draw the badge bigger so it fills the square (the glow and the tips may be cut)
                float grow = size <= 32 ? 0.24f : size <= 48 ? 0.14f : 0f;
                Theme.PaintEmblem(g, RectangleF.Inflate(new RectangleF(0, 0, size, size), size * grow / 2, size * grow / 2));
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            images.Add(ms.ToArray());
        }
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(images[i].Length);
            w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }
}
