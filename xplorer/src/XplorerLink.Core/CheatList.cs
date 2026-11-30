using System.Globalization;
using System.Text;

namespace XplorerLink;

/// <summary>One code line: a 32-bit address/command word and a 16-bit value, as stored (encrypted codes stay encrypted).</summary>
public readonly record struct CheatCode(uint Address, ushort Value)
{
    /// <summary>X-Link writes "$NoCode" for some lines; kept as this placeholder so such a file loads again.</summary>
    public static readonly CheatCode NoCode = new(0xFFFFFFFF, 0xFFFF);

    public bool IsNoCode => this == NoCode;

    public override string ToString() => IsNoCode ? "NoCode" : $"{Address:X8} {Value:X4}";

    /// <summary>Parses "80123456 1234", "$80123456 1234", "801234561234" or "NoCode".</summary>
    public static bool TryParse(string text, out CheatCode code)
    {
        code = default;
        var s = text.Trim().TrimStart('$').Replace(" ", "").Replace("\t", "");
        if (s.Equals("NoCode", StringComparison.OrdinalIgnoreCase))
        {
            code = NoCode;
            return true;
        }
        if (s.Length != 12) return false;
        if (!uint.TryParse(s[..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) ||
            !ushort.TryParse(s[8..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return false;
        code = new CheatCode(a, v);
        return true;
    }
}

public sealed class Cheat(string name)
{
    public string Name { get; set; } = name;
    public List<CheatCode> Codes { get; } = [];
}

public sealed class CheatGame(string name)
{
    public string Name { get; set; } = name;

    /// <summary>
    /// For a title stored in two parts: the position of the ":" that joins them, else -1.
    /// X-Link marks it in text files as ":" followed by character 06h.
    /// </summary>
    public int SplitAt { get; set; } = -1;

    public List<Cheat> Cheats { get; } = [];
}

/// <summary>
/// The cheat list inside the Xplorer ROM, and the X-Link text format ("@Parse FCD").
/// </summary>
/// <remarks>
/// ROM layout (firmware 2.x), starting on a 4 KB boundary and ending at the first 0xFF:
/// <code>
/// game  := name 00, cheatCount(1), cheat * cheatCount
/// cheat := name 00, codeCount(1),  code * codeCount
/// code  := address(4, big endian), value(2, big endian)
/// </code>
/// A long game title is split: its first "cheat" has no codes and ends with a quote,
/// e.g. "Duke Nukem" + " To Kill\"" is shown by X-Link as "Duke Nukem: To Kill".
/// </remarks>
public sealed class CheatList
{
    /// <summary>A game holds at most 255 cheats and a cheat at most 255 codes (1-byte counts in the ROM).</summary>
    public const int MaxItems = 255;

    /// <summary>ROM offset of a pointer (little endian, 1F0xxxxxh) to the list on firmware 2.008.</summary>
    private const int ListPointerOffset = 0x230B8;
    private const int MaxName = 128;

    private static readonly Encoding Latin1 = Encoding.Latin1;

    public List<CheatGame> Games { get; } = [];

    /// <summary>Where the list starts in the ROM image (offset from 1F000000h), or -1 when loaded from text.</summary>
    public int RomOffset { get; private set; } = -1;

    /// <summary>Offset of the FF end marker in the ROM image, or -1 when loaded from text.</summary>
    public int RomEnd { get; private set; } = -1;

    public int CheatCount => Games.Sum(g => g.Cheats.Count);
    public int CodeCount => Games.Sum(g => g.Cheats.Sum(c => c.Codes.Count));

    // ---------------------------------------------------------------- ROM

    /// <summary>Finds and decodes the cheat list in a ROM image (from GetMem 1F000000h, 512 KB).</summary>
    public static CheatList FromRom(byte[] rom)
    {
        foreach (int start in Candidates(rom))
        {
            var list = TryParse(rom, start);
            if (list is { Games.Count: > 0 }) return list;
        }
        throw new XplorerException("No cheat list found in the ROM image.");
    }

    private static IEnumerable<int> Candidates(byte[] rom)
    {
        if (rom.Length >= ListPointerOffset + 4)
        {
            uint p = BitConverter.ToUInt32(rom, ListPointerOffset);
            if ((p & 0xFFF80000) == 0x1F000000) yield return (int)(p & 0x7FFFF);
        }
        // fallback: the list starts on a 4 KB boundary right after erased (FF) flash
        for (int o = 0x1000; o < rom.Length; o += 0x1000)
            if (rom[o - 1] == 0xFF && rom[o] != 0xFF) yield return o;
    }

    private static CheatList? TryParse(byte[] d, int p)
    {
        var list = new CheatList { RomOffset = p };
        while (p < d.Length && d[p] != 0xFF)
        {
            if (!ReadName(d, ref p, out var gameName) || p >= d.Length) return null;
            int cheatCount = d[p++];
            var game = new CheatGame(gameName);
            for (int i = 0; i < cheatCount; i++)
            {
                if (!ReadName(d, ref p, out var cheatName) || p >= d.Length) return null;
                int codeCount = d[p++];
                if (p + codeCount * 6 > d.Length) return null;
                var cheat = new Cheat(cheatName);
                for (int k = 0; k < codeCount; k++, p += 6)
                    cheat.Codes.Add(new CheatCode(
                        (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]),
                        (ushort)(d[p + 4] << 8 | d[p + 5])));
                game.Cheats.Add(cheat);
            }
            // second half of a long title
            if (game.Cheats.Count > 0 && game.Cheats[0].Codes.Count == 0 && game.Cheats[0].Name.EndsWith('"'))
            {
                game.SplitAt = game.Name.Length;
                game.Name += ":" + game.Cheats[0].Name[..^1];
                game.Cheats.RemoveAt(0);
            }
            list.Games.Add(game);
        }
        list.RomEnd = p;
        return p < d.Length ? list : null;
    }

    private static bool ReadName(byte[] d, ref int p, out string name)
    {
        name = "";
        int end = Array.IndexOf(d, (byte)0, p, Math.Min(MaxName + 1, d.Length - p));
        if (end < 0) return false;
        for (int i = p; i < end; i++)
            if (d[i] < 0x20 || d[i] == 0x7F || d[i] == 0xFF) return false;
        name = Latin1.GetString(d, p, end - p);
        p = end + 1;
        return true;
    }

    /// <summary>
    /// Encodes the list in the ROM layout (without the FF terminator).
    /// A game name with ':' is split as the firmware stores it (see remarks).
    /// </summary>
    public byte[] ToRomBytes()
    {
        var ms = new MemoryStream();
        void Name(string s, string what)
        {
            if (s.Length == 0) throw new XplorerException($"{what}: empty name.");
            if (s.Length > MaxName) throw new XplorerException($"{what}: name longer than {MaxName} characters.");
            foreach (char ch in s)
                if (ch < 0x20 || ch == 0x7F || ch > 0xFE)
                    throw new XplorerException($"{what}: the name has a character the cartridge cannot store.");
            ms.Write(Latin1.GetBytes(s));
            ms.WriteByte(0);
        }

        foreach (var g in Games)
        {
            string head = g.Name, tail = "";
            int colon = g.SplitAt > 0 && g.SplitAt < g.Name.Length && g.Name[g.SplitAt] == ':' ? g.SplitAt : -1;
            if (colon > 0)
            {
                head = g.Name[..colon];
                tail = g.Name[(colon + 1)..];
            }
            int count = g.Cheats.Count + (colon > 0 ? 1 : 0);
            if (count > MaxItems) throw new XplorerException($"\"{g.Name}\": more than {MaxItems} cheats.");
            Name(head, $"Game \"{g.Name}\"");
            ms.WriteByte((byte)count);
            if (colon > 0)
            {
                Name(tail + "\"", $"Game \"{g.Name}\"");
                ms.WriteByte(0);
            }
            foreach (var c in g.Cheats)
            {
                var where = $"\"{g.Name}\" / \"{c.Name.Trim()}\"";
                if (c.Codes.Count > MaxItems) throw new XplorerException($"{where}: more than {MaxItems} codes.");
                if (c.Codes.Any(x => x.IsNoCode))
                    throw new XplorerException($"{where}: has a $NoCode line (from an X-Link file). Enter the real code, or download the list from the cartridge.");
                Name(c.Name, where);
                ms.WriteByte((byte)c.Codes.Count);
                foreach (var code in c.Codes)
                {
                    ms.WriteByte((byte)(code.Address >> 24));
                    ms.WriteByte((byte)(code.Address >> 16));
                    ms.WriteByte((byte)(code.Address >> 8));
                    ms.WriteByte((byte)code.Address);
                    ms.WriteByte((byte)(code.Value >> 8));
                    ms.WriteByte((byte)code.Value);
                }
            }
        }
        return ms.ToArray();
    }

    /// <summary>
    /// Builds a new ROM image: <paramref name="baseRom"/> (read from the cartridge just before) with
    /// only the cheat list area replaced. Everything else (firmware, settings) stays byte for byte.
    /// </summary>
    public static byte[] BuildRomImage(byte[] baseRom, CheatList list, out int areaStart, out int areaEnd)
    {
        var old = FromRom(baseRom);
        areaStart = old.RomOffset;
        // the area runs from the list start up to the next non-erased data (or the end of the ROM)
        int p = old.RomEnd;
        while (p < baseRom.Length && baseRom[p] == 0xFF) p++;
        areaEnd = p;

        var bytes = list.ToRomBytes();
        int room = areaEnd - areaStart - 1;           // keep at least one FF as the end marker
        if (bytes.Length > room)
            throw new XplorerException(
                $"The cheat list is too big for the cartridge: {bytes.Length:N0} bytes, room for {room:N0} bytes.");

        var image = (byte[])baseRom.Clone();
        Array.Fill(image, (byte)0xFF, areaStart, areaEnd - areaStart);
        bytes.CopyTo(image, areaStart);

        // self-check: the new image must decode to exactly this list
        var check = FromRom(image);
        if (check.RomOffset != areaStart || check.ToXlinkText() != list.ToXlinkText())
            throw new XplorerException("Internal check failed: the new ROM image does not decode to the same list.");
        for (int i = 0; i < image.Length; i++)
            if ((i < areaStart || i >= areaEnd) && image[i] != baseRom[i])
                throw new XplorerException("Internal check failed: the new ROM image changes bytes outside the cheat area.");
        return image;
    }

    // ---------------------------------------------------------------- X-Link text

    /// <summary>The list as an X-Link cheat file (CRLF, Latin-1), the same layout X-Link writes in codes\XCheats.txt.</summary>
    public string ToXlinkText()
    {
        var sb = new StringBuilder();
        sb.Append("\r\n@Parse FCD\r\n// Xplorer, Cheat Codes, Downloaded by Xplorer Link\r\n\r\n//-----\r\n\r\n");
        foreach (var g in Games)
        {
            var title = g.SplitAt > 0 && g.SplitAt < g.Name.Length && g.Name[g.SplitAt] == ':'
                ? g.Name.Insert(g.SplitAt + 1, "\x06")
                : g.Name;
            sb.Append('"').Append(title).Append("\"\r\n");
            foreach (var c in g.Cheats)
            {
                sb.Append(c.Name).Append("\r\n");
                foreach (var code in c.Codes) sb.Append('$').Append(code).Append("\r\n");
            }
            sb.Append("\r\n//========\r\n\r\n");
        }
        return sb.ToString();
    }

    public void SaveXlinkText(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToXlinkText(), Latin1);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// Reads an X-Link cheat file: <c>"Game"</c> lines start a game, <c>$XXXXXXXX YYYY</c> lines are codes,
    /// any other non-empty line is a cheat name. Lines starting with // or @ are ignored.
    /// </summary>
    public static CheatList FromXlinkText(string text)
    {
        var list = new CheatList();
        CheatGame? game = null;
        Cheat? cheat = null;
        int lineNo = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var line = raw;
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith("//") || t.StartsWith('@')) continue;
            if (t.StartsWith('"'))
            {
                var title = t.Trim('"');
                int split = title.IndexOf(":\x06", StringComparison.Ordinal);
                game = new CheatGame(title.Replace("\x06", "")) { SplitAt = split };
                cheat = null;
                list.Games.Add(game);
            }
            else if (t.StartsWith('$'))
            {
                if (cheat is null) throw new FormatException($"Line {lineNo}: code without a cheat name.");
                if (!CheatCode.TryParse(t, out var code)) throw new FormatException($"Line {lineNo}: bad code '{t}'.");
                cheat.Codes.Add(code);
            }
            else
            {
                if (game is null) throw new FormatException($"Line {lineNo}: cheat '{t}' before the first \"game\" line.");
                cheat = new Cheat(line.TrimEnd('\r'));
                game.Cheats.Add(cheat);
            }
        }
        return list;
    }

    public static CheatList LoadXlinkText(string path) => FromXlinkText(File.ReadAllText(path, Latin1));
}
