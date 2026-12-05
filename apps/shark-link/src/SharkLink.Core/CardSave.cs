using System.Text;

namespace SharkLink;

/// <summary>
/// One save on a memory card as the GameShark lists it (74h): file name and size. The title and icon come
/// from the save's first 256 bytes (frame 0: "SC", title, palette; frame 1: the icon picture).
/// </summary>
public sealed record CardSave(string Name, int Size)
{
    public int Blocks => Size / GameSharkClient.CardBlock;
    public string Title { get; init; } = "";

    /// <summary>The first icon picture, 16 x 16 ARGB (transparent where the colour is 0000h), or null.</summary>
    public int[]? Icon { get; init; }

    /// <summary>The FreePSXBoot exploit's directory entry (not a real save).</summary>
    public bool IsFreePsxBoot => Name.StartsWith("FreePSXBoot", StringComparison.Ordinal);

    /// <summary>The bytes to read for <see cref="WithHeader"/>.</summary>
    public const int HeaderSize = 256;

    /// <summary>Adds title and icon from the save's first 256 bytes (left empty when it has no "SC" header).</summary>
    public CardSave WithHeader(ReadOnlySpan<byte> head)
    {
        if (head.Length < HeaderSize || head[0] != (byte)'S' || head[1] != (byte)'C') return this;
        return this with { Title = TitleToAscii(head.Slice(4, 0x40)), Icon = IconToArgb(head) };
    }

    public const int IconSize = 16;

    /// <summary>
    /// The save icon: the 16-colour palette is at offset 60h of the first frame (15-bit, red in bits 0-4,
    /// colour 0000h transparent), the picture (16 x 16, 4 bit, left pixel in the low nibble) is frame 1.
    /// </summary>
    public static int[] IconToArgb(ReadOnlySpan<byte> head)
    {
        var pal = new int[16];
        for (int i = 0; i < 16; i++)
        {
            int c = head[0x60 + i * 2] | head[0x61 + i * 2] << 8;
            int r = (c & 31) * 255 / 31, g = (c >> 5 & 31) * 255 / 31, b = (c >> 10 & 31) * 255 / 31;
            pal[i] = c == 0 ? 0 : unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
        }
        var px = new int[IconSize * IconSize];
        for (int i = 0; i < 128; i++)
        {
            px[i * 2] = pal[head[0x80 + i] & 15];
            px[i * 2 + 1] = pal[head[0x80 + i] >> 4];
        }
        return px;
    }

    /// <summary>Header size of the DOS X-Link ".PSX" save file (the format Xplorer Link uses too).</summary>
    public const int PsxHeader = 0x36;

    /// <summary>
    /// The DOS X-Link ".PSX" file: 36h-byte header (file name at 0, the first 16 characters of the title in
    /// ASCII at 15h), then the save.
    /// </summary>
    public byte[] ToPsxFile(byte[] data)
    {
        var file = new byte[PsxHeader + data.Length];
        var name = Encoding.ASCII.GetBytes(Name);
        Array.Copy(name, file, Math.Min(name.Length, 0x14));
        var title = Encoding.ASCII.GetBytes(Title);
        Array.Copy(title, 0, file, 0x15, Math.Min(title.Length, 16));
        data.CopyTo(file, PsxHeader);
        return file;
    }

    /// <summary>Reads a DOS X-Link .PSX file: file name at 0, save data after the 36h-byte header.</summary>
    public static (string Name, byte[] Data) FromPsxFile(byte[] file)
    {
        if (file.Length < PsxHeader + GameSharkClient.CardBlock || (file.Length - PsxHeader) % GameSharkClient.CardBlock != 0)
            throw new SharkException("This is not an X-Link .PSX save (wrong size).");
        string name = Ascii(file.AsSpan(0, 0x15));
        if (name.Length == 0) throw new SharkException("This .PSX save has no file name.");
        return (name, file[PsxHeader..]);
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
    /// The save title (Shift-JIS) as ASCII: full-width letters, digits and punctuation become their ASCII
    /// forms, other characters '?'; stops at a 00h.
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
