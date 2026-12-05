using System.Text;

namespace XplorerLink;

/// <summary>One save on a memory card (a directory entry that starts a file).</summary>
public sealed record MemoryCardSave(int Block, string FileName, string Title, int Size, int[] Blocks)
{
    public int BlockCount => Size / MemoryCard.BlockSize;

    /// <summary>The first icon picture, 16 x 16 ARGB (transparent where the colour is 0000h), or null.</summary>
    public int[]? Icon { get; init; }
}

/// <summary>
/// The PS1 memory card layout as the DOS X-Link 1.09 reads it: 128 KB in 1024 frames of 128 bytes,
/// 16 blocks of 8 KB. Block 0 holds the header ("MC") and 15 directory frames; directory frame n
/// describes block n: byte 0 = 51h for the first block of a file, 32-bit size at 4, next block at 8
/// (0-based, FFh = end), file name at 0Ah. The first frame of a save starts with "SC", its title
/// (Shift-JIS, 40h bytes) at offset 4.
/// </summary>
public static class MemoryCard
{
    public const int FrameSize = 0x80;
    public const int Frames = 0x400;
    public const int CardSize = Frames * FrameSize;         // 128 KB
    public const int BlockSize = 0x2000;                     // 8 KB
    public const int FramesPerBlock = BlockSize / FrameSize; // 64
    public const int DirectoryFrames = 16;                   // block 0: header + 15 entries
    public const int PsxHeader = 0x36;

    /// <summary>Checks the "MC" header in frame 0 of the 16 directory frames (2 KB).</summary>
    public static bool IsFormatted(ReadOnlySpan<byte> directory) =>
        directory.Length >= FrameSize && directory[0] == (byte)'M' && directory[1] == (byte)'C';

    /// <summary>
    /// A FreePSXBoot card: a directory entry named "FreePSXBoot" (51h, with a size the BIOS overflows on);
    /// the rest of the directory is zero, so it has no normal saves and no free blocks.
    /// </summary>
    public static bool IsFreePsxBoot(ReadOnlySpan<byte> directory)
    {
        if (directory.Length < DirectoryFrames * FrameSize) return false;
        for (int n = 1; n < DirectoryFrames; n++)
            if (directory[n * FrameSize] == 0x51 && Ascii(directory.Slice(n * FrameSize + 0x0A, 0x14)).StartsWith("FreePSXBoot", StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>The blocks that start a file (directory byte 0 = 51h).</summary>
    public static IEnumerable<int> FirstBlocks(byte[] directory)
    {
        for (int n = 1; n < DirectoryFrames; n++)
            if (directory[n * FrameSize] == 0x51) yield return n;
    }

    /// <summary>
    /// The save that starts at block n: name and size from the directory, the block chain,
    /// and the title from the save's first frame (pass null when it is not read: no title).
    /// </summary>
    public static MemoryCardSave ReadEntry(byte[] directory, int block, byte[]? firstFrame)
    {
        var d = directory.AsSpan(block * FrameSize, FrameSize);
        int size = d[4] | d[5] << 8 | d[6] << 16 | d[7] << 24;
        if (size <= 0 || size % BlockSize != 0 || size > 15 * BlockSize)
            throw new XplorerException($"Memory card block {block}: size {size} is not a whole number of 8 KB blocks.");
        var chain = new List<int>();
        for (int n = block; ;)
        {
            if (chain.Contains(n) || chain.Count >= 15)
                throw new XplorerException($"Memory card block {block}: the block chain loops (corrupt card).");
            chain.Add(n);
            int next = directory[n * FrameSize + 8];
            if (next == 0xFF) break;
            n = next + 1;
            if (n is < 1 or >= DirectoryFrames)
                throw new XplorerException($"Memory card block {block}: the block chain points outside the card (corrupt card).");
        }
        if (chain.Count * BlockSize != size)
            throw new XplorerException($"Memory card block {block}: {chain.Count} blocks in the chain, but the size says {size / BlockSize} (corrupt card).");
        string name = Ascii(d.Slice(0x0A, 0x14));
        string title = firstFrame is { Length: >= 0x44 } f && f[0] == (byte)'S' && f[1] == (byte)'C'
            ? TitleToAscii(f.AsSpan(4, 0x40))
            : "";
        return new MemoryCardSave(block, name, title, size, chain.ToArray());
    }

    public const int IconSize = 16;

    /// <summary>
    /// The save icon: the 16-colour palette is at offset 60h of the save's first frame (15-bit, red in
    /// bits 0-4, colour 0000h transparent), the picture (16 x 16, 4 bit, left pixel in the low nibble)
    /// is the next frame. Frames 2 and 3 hold the other pictures of an animated icon (not used here).
    /// </summary>
    public static int[]? IconToArgb(ReadOnlySpan<byte> titleFrame, ReadOnlySpan<byte> iconFrame)
    {
        if (titleFrame.Length < FrameSize || iconFrame.Length < FrameSize) return null;
        if (titleFrame[0] != (byte)'S' || titleFrame[1] != (byte)'C') return null;
        var pal = new int[16];
        for (int i = 0; i < 16; i++)
        {
            int c = titleFrame[0x60 + i * 2] | titleFrame[0x61 + i * 2] << 8;
            int r = (c & 31) * 255 / 31, g = (c >> 5 & 31) * 255 / 31, b = (c >> 10 & 31) * 255 / 31;
            pal[i] = c == 0 ? 0 : unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
        }
        var px = new int[IconSize * IconSize];
        for (int i = 0; i < FrameSize; i++)
        {
            px[i * 2] = pal[iconFrame[i] & 15];
            px[i * 2 + 1] = pal[iconFrame[i] >> 4];
        }
        return px;
    }

    /// <summary>Blocks that may be used for a new save: directory byte 0 = A0h (free) or A1h..A3h (deleted).</summary>
    public static List<int> FreeBlocks(byte[] directory)
    {
        var free = new List<int>();
        for (int n = 1; n < DirectoryFrames; n++)
            if ((directory[n * FrameSize] & 0xF0) == 0xA0) free.Add(n);
        return free;
    }

    /// <summary>Is there a save with this file name on the card (a first block 51h with the same name)?</summary>
    public static bool HasFile(byte[] directory, string fileName) =>
        FirstBlocks(directory).Any(n => Ascii(directory.AsSpan(n * FrameSize + 0x0A, 0x14)) == fileName);

    /// <summary>
    /// The frames to write for a new save, as the DOS X-Link 1.09 lays them out (code at 23370h):
    /// the first free blocks in order; directory frame per block: 51h first / 52h middle / 53h last
    /// (51h for a single block), size (blocks x 2000h) and file name only in the first, next block at 8
    /// (0-based, FFFFh at the end), XOR of bytes 0..7Eh at 7Fh. Order (safer than DOS, which writes each
    /// directory frame before its data): all data frames first, then the directory frames from the last
    /// block to the first, so an interrupted copy leaves the card's directory unchanged.
    /// </summary>
    public static List<(int Frame, byte[] Data)> WritePlan(byte[] directory, string fileName, byte[] data)
    {
        if (data.Length == 0 || data.Length % BlockSize != 0 || data.Length > 15 * BlockSize)
            throw new XplorerException($"A save must be whole 8 KB blocks (this one is {data.Length} bytes).");
        if (data[0] != (byte)'S' || data[1] != (byte)'C')
            throw new XplorerException("This is not a memory card save (it does not start with \"SC\").");
        if (fileName.Length is 0 or > 20 || fileName.Any(c => c is < ' ' or > '~'))
            throw new XplorerException($"The file name \"{fileName}\" is not a valid memory card file name.");
        if (HasFile(directory, fileName))
            throw new XplorerException($"The card already has a save named {fileName}.");
        int need = data.Length / BlockSize;
        var free = FreeBlocks(directory);
        if (free.Count < need)
            throw new XplorerException($"Not enough free blocks on the card: the save needs {need}, {free.Count} free.");
        var blocks = free.Take(need).ToArray();

        var plan = new List<(int, byte[])>();
        for (int k = 0; k < need; k++)
            for (int f = 0; f < FramesPerBlock; f++)
                plan.Add((blocks[k] * FramesPerBlock + f, data[((k * FramesPerBlock + f) * FrameSize)..((k * FramesPerBlock + f + 1) * FrameSize)]));
        for (int k = need - 1; k >= 0; k--)
        {
            var d = new byte[FrameSize];
            d[0] = need == 1 || k == 0 ? (byte)0x51 : k == need - 1 ? (byte)0x53 : (byte)0x52;
            if (k == 0)
            {
                int size = need * BlockSize;
                d[4] = (byte)size; d[5] = (byte)(size >> 8); d[6] = (byte)(size >> 16); d[7] = (byte)(size >> 24);
                System.Text.Encoding.ASCII.GetBytes(fileName).CopyTo(d, 0x0A);
            }
            if (k == need - 1) { d[8] = 0xFF; d[9] = 0xFF; }
            else d[8] = (byte)(blocks[k + 1] - 1);
            d[0x7F] = Xor(d.AsSpan(0, 0x7F));
            plan.Add((blocks[k], d));
        }
        return plan;
    }

    /// <summary>
    /// The frames of block 0 of a freshly formatted card, as the PS1 BIOS lays it out (and as found on a
    /// formatted card): frame 0 "MC" header (XOR 0Eh at 7Fh), frames 1-15 free (A0h, next FFFFh),
    /// frames 16-35 the empty broken-frame list (FFFFFFFFh, FFFFh), frames 36-62 zero, frame 63 a copy
    /// of frame 0. Frame 0 comes last, so an interrupted format does not look like a formatted card.
    /// The save data in blocks 1-15 is left as it is (the blocks are free).
    /// </summary>
    public static List<(int Frame, byte[] Data)> FormatPlan()
    {
        var header = new byte[FrameSize];
        header[0] = (byte)'M'; header[1] = (byte)'C';
        header[0x7F] = Xor(header.AsSpan(0, 0x7F));
        var plan = new List<(int, byte[])>();
        for (int f = 1; f < FramesPerBlock; f++)
        {
            var d = new byte[FrameSize];
            if (f < DirectoryFrames) { d[0] = 0xA0; d[8] = 0xFF; d[9] = 0xFF; }
            else if (f < 36) { d[0] = d[1] = d[2] = d[3] = 0xFF; d[8] = 0xFF; d[9] = 0xFF; }
            else if (f == FramesPerBlock - 1) d = (byte[])header.Clone();
            if (f < 36) d[0x7F] = Xor(d.AsSpan(0, 0x7F));
            plan.Add((f, d));
        }
        plan.Add((0, header));
        return plan;
    }

    private static byte Xor(ReadOnlySpan<byte> b)
    {
        byte x = 0;
        foreach (byte c in b) x ^= c;
        return x;
    }

    /// <summary>Reads a DOS X-Link .PSX file: file name at 0, save data after the 36h-byte header.</summary>
    public static (string FileName, byte[] Data) FromPsxFile(byte[] file)
    {
        if (file.Length < PsxHeader + BlockSize || (file.Length - PsxHeader) % BlockSize != 0)
            throw new XplorerException("This is not an X-Link .PSX save (wrong size).");
        return (Ascii(file.AsSpan(0, 0x15)), file[PsxHeader..]);
    }

    /// <summary>All frames of a save, in chain order.</summary>
    public static IEnumerable<int> FramesOf(MemoryCardSave save) =>
        save.Blocks.SelectMany(b => Enumerable.Range(b * FramesPerBlock, FramesPerBlock));

    /// <summary>
    /// The DOS X-Link ".PSX" file: 36h-byte header (file name at 0, the first 16 characters of the title
    /// in ASCII at 15h), then the save.
    /// </summary>
    public static byte[] ToPsxFile(MemoryCardSave save, byte[] data)
    {
        if (data.Length != save.Size) throw new ArgumentException("Data size does not match the save.", nameof(data));
        var file = new byte[PsxHeader + data.Length];
        var name = Encoding.ASCII.GetBytes(save.FileName);
        Array.Copy(name, file, Math.Min(name.Length, 0x14));
        var title = Encoding.ASCII.GetBytes(save.Title);
        Array.Copy(title, 0, file, 0x15, Math.Min(title.Length, 16));   // the DOS X-Link fills 16 characters
        data.CopyTo(file, PsxHeader);
        return file;
    }

    /// <summary>A DOS-style file name: 8 characters, unsafe characters as '_'.</summary>
    public static string DosFileName(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text)
        {
            if (sb.Length == 8) break;
            sb.Append(c is < '!' or > '~' or '?' or ':' or '.' or '\\' or '/' or '*' or '"' or '<' or '>' or '|' ? '_' : c);
        }
        return sb.Length == 0 ? "SAVE" : sb.ToString();
    }

    private static string Ascii(ReadOnlySpan<byte> b)
    {
        int end = b.IndexOf((byte)0);
        if (end < 0) end = b.Length;
        var sb = new StringBuilder();
        foreach (byte c in b[..end]) sb.Append(c is >= 0x20 and < 0x7F ? (char)c : '?');
        return sb.ToString();
    }

    /// <summary>
    /// The save title (Shift-JIS) as ASCII, as the DOS X-Link shows it: full-width letters, digits and
    /// punctuation become their ASCII forms, other characters '?'; stops at a 00h.
    /// </summary>
    public static string TitleToAscii(ReadOnlySpan<byte> sjis)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < sjis.Length; i++)
        {
            byte b = sjis[i];
            if (b == 0) break;
            if (b is (>= 0x81 and <= 0x9F) or (>= 0xE0 and <= 0xEF))
            {
                if (i + 1 >= sjis.Length) break;
                sb.Append(FullWidth(b << 8 | sjis[++i]));
            }
            else sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '?');
        }
        return sb.ToString().TrimEnd();
    }

    private static char FullWidth(int code) => code switch
    {
        >= 0x824F and <= 0x8258 => (char)('0' + code - 0x824F),
        >= 0x8260 and <= 0x8279 => (char)('A' + code - 0x8260),
        >= 0x8281 and <= 0x829A => (char)('a' + code - 0x8281),
        0x8140 => ' ', 0x8143 => ',', 0x8144 => '.', 0x8146 => ':', 0x8147 => ';', 0x8148 => '?',
        0x8149 => '!', 0x814F => '^', 0x8151 => '_', 0x815B or 0x815C or 0x815D or 0x817C => '-',
        0x815E => '/', 0x815F => '\\', 0x8160 => '~', 0x8162 => '|', 0x8165 or 0x8166 => '\'',
        0x8167 or 0x8168 => '"', 0x8169 => '(', 0x816A => ')', 0x816D => '[', 0x816E => ']',
        0x816F => '{', 0x8170 => '}', 0x8171 => '<', 0x8172 => '>', 0x817B => '+', 0x8181 => '=',
        0x8183 => '<', 0x8184 => '>', 0x8190 => '$', 0x8193 => '%', 0x8194 => '#', 0x8195 => '&',
        0x8196 => '*', 0x8197 => '@',
        _ => '?',
    };
}
