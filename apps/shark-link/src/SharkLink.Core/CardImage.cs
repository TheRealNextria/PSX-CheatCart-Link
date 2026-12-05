using System.Text;

namespace SharkLink;

/// <summary>
/// A whole memory card as a 128 KB .mcd / .mcr image (the raw card: 1024 frames of 128 bytes, 16 blocks
/// of 8 KB; block 0 holds the "MC" header and the directory). The GameShark only reaches the card through
/// the BIOS file functions, so Shark Link builds images from the saves (<see cref="Build"/>) and writes an
/// image by writing its saves (<see cref="Saves"/>): the saves are the same, the layout may differ, and a
/// card that is not plain saves (FreePSXBoot) cannot be written this way.
/// </summary>
public static class CardImage
{
    public const int FrameSize = 0x80;
    public const int Size = 0x20000;                       // 128 KB
    public const int BlockSize = GameSharkClient.CardBlock; // 8 KB
    public const int FramesPerBlock = BlockSize / FrameSize; // 64
    public const int SaveBlocks = 15;

    /// <summary>
    /// Builds a freshly formatted card (as the PS1 BIOS lays it out) with the saves in blocks 1-15 in order:
    /// directory frame per block 51h first / 52h middle / 53h last, size and name in the first, next block
    /// at 8 (0-based, FFFFh at the end), XOR of bytes 0..7Eh at 7Fh.
    /// </summary>
    public static byte[] Build(IReadOnlyList<(string Name, byte[] Data)> saves)
    {
        int total = saves.Sum(s => s.Data.Length / BlockSize);
        if (total > SaveBlocks) throw new SharkException($"The saves need {total} blocks; a card has {SaveBlocks}.");
        var image = new byte[Size];
        Frame(image, 0)[0] = (byte)'M';
        Frame(image, 0)[1] = (byte)'C';
        Seal(image, 0);
        for (int f = 1; f < FramesPerBlock; f++)
        {
            var d = Frame(image, f);
            if (f <= SaveBlocks) { d[0] = 0xA0; d[8] = 0xFF; d[9] = 0xFF; }
            else if (f < 36) { d[0] = d[1] = d[2] = d[3] = 0xFF; d[8] = 0xFF; d[9] = 0xFF; }
            else if (f == FramesPerBlock - 1) Frame(image, 0).CopyTo(d);
            if (f < 36) Seal(image, f);
        }
        int block = 1;
        foreach (var (name, data) in saves)
        {
            if (data.Length == 0 || data.Length % BlockSize != 0)
                throw new SharkException($"{name} is not whole 8 KB blocks ({data.Length} bytes).");
            int n = data.Length / BlockSize;
            for (int k = 0; k < n; k++)
            {
                var d = Frame(image, block + k);
                d.Clear();
                d[0] = n == 1 || k == 0 ? (byte)0x51 : k == n - 1 ? (byte)0x53 : (byte)0x52;
                if (k == 0)
                {
                    BitConverter.TryWriteBytes(d.Slice(4, 4), data.Length);
                    Encoding.ASCII.GetBytes(name).CopyTo(d[0x0A..]);
                }
                if (k == n - 1) { d[8] = 0xFF; d[9] = 0xFF; }
                else d[8] = (byte)(block + k);       // the next block, 0-based (block + k + 1 - 1)
                Seal(image, block + k);
                data.AsSpan(k * BlockSize, BlockSize).CopyTo(image.AsSpan((block + k) * BlockSize));
            }
            block += n;
        }
        return image;
    }

    /// <summary>
    /// The saves in an image (name and data, in directory order). Throws for a file that is not a card
    /// image, an unformatted card, a FreePSXBoot card or a broken directory.
    /// </summary>
    public static List<(string Name, byte[] Data)> Saves(byte[] image)
    {
        if (image.Length != Size)
            throw new SharkException($"This is not a memory card image: it must be exactly 128 KB ({Size} bytes).");
        if (image[0] != (byte)'M' || image[1] != (byte)'C')
            throw new SharkException("This image is not a formatted memory card (no \"MC\" header).");
        var saves = new List<(string, byte[])>();
        for (int b = 1; b <= SaveBlocks; b++)
        {
            var d = Frame(image, b);
            if (d[0] != 0x51) continue;
            string name = Ascii(d.Slice(0x0A, 0x14));
            if (name.StartsWith("FreePSXBoot", StringComparison.Ordinal))
                throw new SharkException("This is a FreePSXBoot image. The GameShark can only write normal saves to a card, " +
                                         "not the special directory FreePSXBoot needs: use Xplorer Link or a memory card tool for it.");
            int size = BitConverter.ToInt32(d.Slice(4, 4));
            if (size <= 0 || size % BlockSize != 0 || size > SaveBlocks * BlockSize)
                throw new SharkException($"Block {b} ({name}): size {size} is not a whole number of 8 KB blocks.");
            var data = new byte[size];
            int n = b, k = 0;
            var seen = new HashSet<int>();
            while (true)
            {
                if (!seen.Add(n) || k * BlockSize >= size)
                    throw new SharkException($"Block {b} ({name}): the block chain does not fit the size (broken image).");
                image.AsSpan(n * BlockSize, BlockSize).CopyTo(data.AsSpan(k++ * BlockSize));
                int next = Frame(image, n)[8] | Frame(image, n)[9] << 8;
                if (next == 0xFFFF) break;
                n = next + 1;
                if (n is < 1 or > SaveBlocks)
                    throw new SharkException($"Block {b} ({name}): the block chain points outside the card (broken image).");
            }
            if (k * BlockSize != size)
                throw new SharkException($"Block {b} ({name}): {k} blocks in the chain, but the size says {size / BlockSize}.");
            if (name.Length == 0) throw new SharkException($"Block {b}: a save without a file name.");
            saves.Add((name, data));
        }
        return saves;
    }

    private static Span<byte> Frame(byte[] image, int frame) => image.AsSpan(frame * FrameSize, FrameSize);

    private static void Seal(byte[] image, int frame)
    {
        var d = Frame(image, frame);
        byte x = 0;
        for (int i = 0; i < 0x7F; i++) x ^= d[i];
        d[0x7F] = x;
    }

    private static string Ascii(ReadOnlySpan<byte> b)
    {
        int end = b.IndexOf((byte)0);
        if (end < 0) end = b.Length;
        var sb = new StringBuilder();
        foreach (byte c in b[..end]) sb.Append(c is >= 0x20 and < 0x7F ? (char)c : '?');
        return sb.ToString();
    }
}
