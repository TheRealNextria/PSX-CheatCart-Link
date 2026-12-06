using System.Text;

namespace XplorerLink;

/// <summary>
/// Layout of the Xplorer / Xploder ROM across firmware releases (found in 45 ROM dumps, 1.091 to 4.55).
/// </summary>
/// <remarks>
/// Every release has an information block that starts with "(C) 1997… FCD … release …":
/// <code>
/// 00h  release text (32 bytes)     20h  date + region letter      38h  type   39h  version
/// B8h  pointer to the cheat list (32 bit, little endian; 1F0xxxxxh or the 9F0xxxxxh mirror)
/// </code>
/// <list type="table">
/// <item>1.09x / 1.97: info 1F022000h (1.091: 1F01E000h), list 1F023000h (1.091: 1F01F000h)</item>
/// <item>2.00x: info 1F023000h, list 1F025000h</item>
/// <item>2.1x / 2.2x PRO: info 1F025000h, list 1F02B000h</item>
/// <item>3.x / 4.x (FX, LIT, petitPRO, DX): info 1F001500h; the pointer leads to a compressed list:
/// compressed size (32 bit LE), decoded size (32 bit LE), then 14-bit LZW codes (MSB first,
/// dictionary 256..16383, no reset).</item>
/// </list>
/// Cheat and game names may hold word codes 01h..07h (the same table in every release and language).
/// </remarks>
public static class XplorerRom
{
    /// <summary>Where the information block can be, as cartridge addresses (most likely first).</summary>
    public static readonly uint[] InfoAddresses = [0x1F023000, 0x1F025000, 0x1F022000, 0x1F01E000, 0x1F001500];

    public const int ListPointerOffset = 0xB8;

    /// <summary>The word codes in names: 01h = "Infinite" ... 07h = "Money".</summary>
    public static readonly string[] Words = ["", "Infinite", "Unlimited", " Lives", "Player", " Energy", " Time", "Money"];

    /// <summary>True when the bytes look like the start of an information block.</summary>
    public static bool IsInfoBlock(ReadOnlySpan<byte> b) =>
        b.Length >= 0x40 && b.StartsWith("(C) 19"u8) && b[..0x20].IndexOf("FCD"u8) > 0;

    /// <summary>Offset of the information block in a ROM image, or -1.</summary>
    public static int FindInfo(byte[] rom)
    {
        foreach (var a in InfoAddresses)
        {
            int o = (int)(a & 0x7FFFF);
            if (o + 0x40 <= rom.Length && IsInfoBlock(rom.AsSpan(o))) return o;
        }
        return -1;
    }

    /// <summary>The list pointer of the information block at <paramref name="info"/> as a ROM offset, or -1.</summary>
    public static int ListOffset(byte[] rom, int info)
    {
        if (info < 0 || info + ListPointerOffset + 4 > rom.Length) return -1;
        uint p = BitConverter.ToUInt32(rom, info + ListPointerOffset);
        if ((p & 0x1FF80000) != 0x1F000000) return -1;      // 1F0xxxxx, 9F0xxxxx or BF0xxxxx
        int o = (int)(p & 0x7FFFF);
        return o < rom.Length ? o : -1;
    }

    /// <summary>LZW end code. The dictionary holds codes 256..3FFEh; it is not reset when full.</summary>
    private const int EndCode = 0x3FFF;

    /// <summary>
    /// Decodes a compressed list (FX / LIT, 3.x and 4.x) at <paramref name="offset"/>: header with the
    /// compressed and decoded size (32 bit LE each), then 14-bit LZW codes (MSB first) up to the end code
    /// 3FFFh. Returns null when it is not such a block.
    /// Lists written by other tools (PS1 Cheat Rom Editor) may have no end code and a stale header (both sizes
    /// still FCD's): the stream is read up to the end code or up to erased flash (FFh, which reads as 3FFFh),
    /// and a shorter result than the header's decoded size is accepted when erased flash follows.
    /// </summary>
    public static byte[]? Decompress(byte[] rom, int offset) => Decompress(rom, offset, out _);

    /// <param name="streamEnd">the ROM offset just after the stream (for the upload's area check)</param>
    public static byte[]? Decompress(byte[] rom, int offset, out int streamEnd)
    {
        streamEnd = -1;
        if (offset < 0 || offset + 8 > rom.Length) return null;
        int packed = BitConverter.ToInt32(rom, offset);
        int size = BitConverter.ToInt32(rom, offset + 4);
        if (packed <= 0 || size <= 0 || size > 0x80000 || packed > rom.Length - offset - 8) return null;

        var dict = new byte[EndCode][];
        for (int i = 0; i < 256; i++) dict[i] = [(byte)i];
        int next = 256;
        var output = new List<byte>(size + 16);
        int prev = -1, bits = 0, p = offset + 8, end = rom.Length;
        bool erasedAfter = false;
        uint buffer = 0;
        while (true)
        {
            while (bits < 14)
            {
                if (p >= end) return null;                  // no end code
                buffer = (buffer << 8) | rom[p++];
                bits += 8;
            }
            bits -= 14;
            int code = (int)(buffer >> bits) & 0x3FFF;
            buffer &= (1u << bits) - 1;
            if (code == EndCode) { erasedAfter = Erased(rom, p); break; }

            byte[] w;
            if (code < next) w = dict[code];
            else if (code == next && prev >= 0) w = [.. dict[prev], dict[prev][0]];
            else if (Erased(rom, p)) { erasedAfter = true; break; }   // padding bits + FFh fill, no end code
            else return null;
            if (output.Count + w.Length > 0x80000) return null;
            output.AddRange(w);
            if (prev >= 0 && next < EndCode) dict[next++] = [.. dict[prev], w[0]];
            prev = code;
        }
        // the header size is the list up to its 4 FF bytes; the stream can hold one byte more
        if (output.Count < size && !erasedAfter) return null;
        streamEnd = p;
        return output.ToArray();
    }

    // erased flash from here on (checked over 256 bytes or up to the end of the image)
    private static bool Erased(byte[] rom, int p)
    {
        int end = Math.Min(rom.Length, p + 0x100);
        for (int i = p; i < end; i++) if (rom[i] != 0xFF) return false;
        return true;
    }

    /// <summary>
    /// Builds a compressed list block exactly like FCD's tool: the list, 4 FF bytes, LZW (dictionary up to
    /// 3FFEh, no reset), end code 3FFFh, the last byte filled with 0 bits, one 00 byte; the header holds
    /// the compressed and the decoded size. Checked against 21 FX / LIT ROMs: byte for byte the same.
    /// <paramref name="extra"/>: one byte more after the 4 FF bytes (not counted in the header's decoded size),
    /// as in many of FCD's lists and as the 4.50 firmware writes it itself when a cheat is added on the console.
    /// </summary>
    public static byte[] Compress(byte[] list, byte? extra = null)
    {
        var data = new byte[list.Length + 4 + (extra is null ? 0 : 1)];
        list.CopyTo(data, 0);
        data.AsSpan(list.Length, 4).Fill(0xFF);
        if (extra is byte x) data[^1] = x;

        var dict = new Dictionary<int, int>();             // (prefix code << 8 | byte) -> code
        var codes = new List<int>(data.Length);
        int next = 256, w = data[0];
        for (int i = 1; i < data.Length; i++)
        {
            int key = w << 8 | data[i];
            if (dict.TryGetValue(key, out int wc)) { w = wc; continue; }
            codes.Add(w);
            if (next < EndCode) dict[key] = next++;
            w = data[i];
        }
        codes.Add(w);
        codes.Add(EndCode);

        var packed = new List<byte>(codes.Count * 14 / 8 + 4);
        uint buffer = 0;
        int bits = 0;
        foreach (int c in codes)
        {
            buffer = (buffer << 14) | (uint)c;
            bits += 14;
            while (bits >= 8)
            {
                bits -= 8;
                packed.Add((byte)(buffer >> bits));
                buffer &= (1u << bits) - 1;
            }
        }
        if (bits > 0) packed.Add((byte)(buffer << (8 - bits)));
        packed.Add(0);

        var block = new byte[8 + packed.Count];
        BitConverter.TryWriteBytes(block.AsSpan(0), packed.Count);
        BitConverter.TryWriteBytes(block.AsSpan(4), list.Length + 4);
        packed.CopyTo(block, 8);
        return block;
    }

    /// <summary>
    /// End of the flash chip in a 512 KB read of the cartridge: 256 KB chips show their first bytes again
    /// at 40000h; the FX carts have 384 KB.
    /// </summary>
    public static int ChipEnd(byte[] rom)
    {
        if (rom.Length >= 0x40100 && rom.AsSpan(0x40000, 0x100).SequenceEqual(rom.AsSpan(0, 0x100))) return 0x40000;
        return Math.Min(rom.Length, 0x60000);
    }

    /// <summary>
    /// A ROM file as the 512 KB the cartridge reads: a 512 KB backup stays as it is; a chip-sized dump
    /// (256 KB: 1.x / 2.00x / LIT, 384 KB: FX) is filled up the way a 512 KB read shows it (a 256 KB chip
    /// again from 40000h, above a 384 KB chip FFh), so <see cref="ChipEnd"/> sees the same chip size.
    /// Returns null for other sizes.
    /// </summary>
    public static byte[]? ToFullImage(byte[] file)
    {
        const int full = 0x80000;
        switch (file.Length)
        {
            case full: return file;
            case 0x40000: return [.. file, .. file];
            case 0x60000:
                var image = new byte[full];
                Array.Fill(image, (byte)0xFF);
                file.CopyTo(image, 0);
                return image;
            default: return null;
        }
    }

    /// <summary>
    /// The 512 KB to send for a burn: the image with FFh above the flash chip. A read shows filler there
    /// (no flash; on a 4.50 PRO "FF 00 FE FF..."); sent back in a 512 KB burn, the cartridge answers "FF" and
    /// shows a purple screen. With FFh it answers "OF". (FX cartridges are now burned with 384 KB only.)
    /// </summary>
    public static byte[] ForBurn(byte[] image)
    {
        var burn = (byte[])image.Clone();
        int chipEnd = ChipEnd(image);
        burn.AsSpan(chipEnd).Fill(0xFF);
        return burn;
    }

    /// <summary>The major release number in "release 2.19 PRO" / "rel 3.3 petitPRO", or 0.</summary>
    public static int MajorRelease(string? release)
    {
        var m = System.Text.RegularExpressions.Regex.Match(release ?? "", @"rel\w*\s+(\d+)\.");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    /// <summary>Encodes a name with the word codes (longest match first, case-sensitive).</summary>
    public static byte[] EncodeWords(string name, Encoding latin1)
    {
        var ms = new MemoryStream();
        int i = 0;
        while (i < name.Length)
        {
            int best = 0;
            for (int k = 1; k < Words.Length; k++)
                if (Words[k].Length > (best == 0 ? 0 : Words[best].Length) &&
                    string.CompareOrdinal(name, i, Words[k], 0, Words[k].Length) == 0)
                    best = k;
            if (best > 0)
            {
                ms.WriteByte((byte)best);
                i += Words[best].Length;
            }
            else
            {
                ms.Write(latin1.GetBytes(name[i].ToString()));
                i++;
            }
        }
        return ms.ToArray();
    }
}
