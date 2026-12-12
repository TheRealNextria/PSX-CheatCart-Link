using System.Globalization;
using System.Text;

namespace SharkLink;

/// <summary>One code line: 32-bit address/command word and a 16-bit value.</summary>
public readonly record struct CheatCode(uint Address, ushort Value)
{
    public override string ToString() => $"{Address:X8} {Value:X4}";

    /// <summary>Parses "80123456 1234", "$80123456 1234" or "801234561234".</summary>
    public static bool TryParse(string text, out CheatCode code)
    {
        code = default;
        var s = text.Trim().TrimStart('$').Replace(" ", "").Replace("\t", "");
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

    /// <summary>Bit 7 of the code count: the cheat is switched on by default (GSPro writes " .off" when it is not).</summary>
    public bool On { get; set; } = true;

    /// <summary>GameShark 1.99 stores a game's master codes apart from its cheats; such a list shows them as this cheat.</summary>
    public bool IsMaster { get; set; }

    public List<CheatCode> Codes { get; } = [];

    /// <summary>The name bytes as read (with their tokens), reused while the name is unchanged.</summary>
    internal RawName? RomName { get; set; }
}

public sealed class CheatGame(string name)
{
    public string Name { get; set; } = name;
    public List<Cheat> Cheats { get; } = [];
    internal RawName? RomName { get; set; }
}

/// <summary>A name as found in a list: its text, its bytes and the format they belong to.</summary>
internal sealed record RawName(string Text, byte[] Bytes, ListFormat Format);

/// <summary>
/// The GameShark code list, as the cartridge stores it and sends it to the PC, and as a GSPro text file.
/// </summary>
/// <remarks>
/// Format V2 (GameShark 2.x, Pro 3.x, and the PC transfer of commands 7Ch / 7Dh):
/// <code>
/// list  := gameCount (4 bytes, big endian), game * gameCount, [00h]
/// game  := name 00h, cheatCount (1 byte), cheat * cheatCount
/// cheat := name 00h, flags (bit 7 = on by default, bits 0..6 = code count), code * count
/// code  := address (4 bytes, big endian), value (2 bytes, big endian)
/// </code>
/// Format V1 (GameShark 1.99, ROM only):
/// <code>
/// game  := name 00h, '0' + cheatCount, '0' + masterCount, [pad to 4], master code * masterCount, cheat * cheatCount
/// cheat := name 00h, '0' + codeCount, '1' (on) or '0', [pad to 4], code * codeCount
/// code  := address (4 bytes, little endian), value (2 bytes, little endian), 00h 00h
/// </code>
/// The padding (00h bytes, to a multiple of 4 from the list start) is only there before codes.
/// The list ends with the first game whose name starts with FFh (erased flash).
/// Names use word tokens, see <see cref="NameCodec"/>.
/// </remarks>
public sealed class CheatList
{
    /// <summary>A game holds at most 255 cheats (1-byte count), a cheat at most 127 codes (7 bits).</summary>
    public const int MaxCheats = 255;
    public const int MaxCodes = 127;


    public List<CheatGame> Games { get; } = [];

    /// <summary>The format the list was read in (a ROM can be V1); uploads to the cartridge always use V2.</summary>
    public ListFormat Format { get; set; } = ListFormat.V2;

    /// <summary>V2: a 00h byte follows the last game (the cartridge sends one; some ROMs have none).</summary>
    public bool Terminator { get; set; } = true;

    public int CheatCount => Games.Sum(g => g.Cheats.Count);
    public int CodeCount => Games.Sum(g => g.Cheats.Sum(c => c.Codes.Count));

    /// <summary>A deep copy (keeps the names' raw bytes, so an unchanged list encodes byte for byte the same).</summary>
    public CheatList Clone()
    {
        var copy = new CheatList { Format = Format, Terminator = Terminator };
        foreach (var g in Games)
        {
            var game = new CheatGame(g.Name) { RomName = g.RomName };
            foreach (var c in g.Cheats)
            {
                var cheat = new Cheat(c.Name) { On = c.On, IsMaster = c.IsMaster, RomName = c.RomName };
                cheat.Codes.AddRange(c.Codes);
                game.Cheats.Add(cheat);
            }
            copy.Games.Add(game);
        }
        return copy;
    }

    /// <summary>True when both lists hold the same games, cheats, flags and codes.</summary>
    public bool SameContent(CheatList other)
    {
        if (Games.Count != other.Games.Count) return false;
        for (int i = 0; i < Games.Count; i++)
        {
            var a = Games[i];
            var b = other.Games[i];
            if (a.Name != b.Name || a.Cheats.Count != b.Cheats.Count) return false;
            for (int k = 0; k < a.Cheats.Count; k++)
            {
                var x = a.Cheats[k];
                var y = b.Cheats[k];
                if (x.Name != y.Name || x.On != y.On || x.IsMaster != y.IsMaster || !x.Codes.SequenceEqual(y.Codes)) return false;
            }
        }
        return true;
    }

    // ---------------------------------------------------------------- binary

    /// <summary>Reads the list as the cartridge sends it (command 7Dh). Throws when it is not a valid list.</summary>
    public static CheatList FromCodeBlob(byte[] blob)
    {
        var list = TryParseV2(blob, 0, blob.Length, requireGames: false, out int end)
                   ?? throw new SharkException("The code list from the GameShark could not be read (damaged or unknown format).");
        if (end != blob.Length && !IsErasedFill(blob, end))
            throw new SharkException($"The code list from the GameShark has {blob.Length - end} unexpected bytes at its end.");
        return list;
    }

    /// <summary>
    /// Some cartridges answer 7Dh with the whole list area (86016 bytes): the list, then erased flash (FFh).
    /// After a shorter list was uploaded, the end of the older, longer list is still in the flash behind the
    /// new 00h end byte (the cartridge writes only the bytes it gets); the cartridge reads the list by its
    /// counts and ignores it. Returns the list up to and including its end byte, so it compares with what an
    /// upload sends; <paramref name="leftover"/> is the number of bytes other than FFh after it.
    /// A blob that is not a valid list comes back unchanged.
    /// </summary>
    public static byte[] TrimAfterList(byte[] blob, out int leftover)
    {
        leftover = 0;
        if (TryParseV2(blob, 0, blob.Length, requireGames: false, out int end) is null || end == blob.Length) return blob;
        var tail = blob.AsSpan(end);
        leftover = tail.Length - tail.Count((byte)0xFF);
        return blob[..end];
    }

    /// <summary>Length of the blob without the erased flash (FFh) at its end.</summary>
    public static int UsedLength(byte[] blob) => blob.AsSpan().LastIndexOfAnyExcept((byte)0xFF) + 1;

    private static bool IsErasedFill(byte[] blob, int from) => blob.AsSpan(from).IndexOfAnyExcept((byte)0xFF) < 0;

    /// <summary>The list in format V2 with the 00h end byte: what command 7Ch sends to the cartridge.</summary>
    public byte[] ToCodeBlob() => ToBytes(ListFormat.V2, terminator: true);

    /// <summary>Encodes the list. Throws <see cref="SharkException"/> for names or counts the format cannot hold.</summary>
    public byte[] ToBytes(ListFormat format, bool terminator)
    {
        var ms = new MemoryStream();
        if (format == ListFormat.V2)
        {
            Span<byte> head = [(byte)(Games.Count >> 24), (byte)(Games.Count >> 16), (byte)(Games.Count >> 8), (byte)Games.Count];
            ms.Write(head);
            foreach (var g in Games)
            {
                if (g.Cheats.Count > MaxCheats) throw new SharkException($"\"{g.Name}\" has {g.Cheats.Count} cheats; at most {MaxCheats} fit.");
                WriteName(ms, g.Name, g.RomName, format, "game");
                ms.WriteByte((byte)g.Cheats.Count);
                foreach (var c in g.Cheats)
                {
                    if (c.Codes.Count > MaxCodes) throw new SharkException($"\"{g.Name}\" / \"{c.Name}\" has {c.Codes.Count} codes; at most {MaxCodes} fit.");
                    WriteName(ms, c.Name, c.RomName, format, "cheat");
                    ms.WriteByte((byte)((c.On ? 0x80 : 0) | c.Codes.Count));
                    foreach (var code in c.Codes)
                    {
                        ms.Write([(byte)(code.Address >> 24), (byte)(code.Address >> 16), (byte)(code.Address >> 8), (byte)code.Address,
                            (byte)(code.Value >> 8), (byte)code.Value]);
                    }
                }
            }
            if (terminator) ms.WriteByte(0);
        }
        else
        {
            void Pad() { while (ms.Length % 4 != 0) ms.WriteByte(0); }
            void Codes(IEnumerable<CheatCode> codes)
            {
                foreach (var code in codes)
                    ms.Write([(byte)code.Address, (byte)(code.Address >> 8), (byte)(code.Address >> 16), (byte)(code.Address >> 24),
                        (byte)code.Value, (byte)(code.Value >> 8), 0, 0]);
            }
            foreach (var g in Games)
            {
                var masters = g.Cheats.Where(c => c.IsMaster).ToList();
                var cheats = g.Cheats.Where(c => !c.IsMaster).ToList();
                var masterCodes = masters.SelectMany(m => m.Codes).ToList();
                if (cheats.Count > 0xCF || masterCodes.Count > 0xCF) throw new SharkException($"\"{g.Name}\" has too many cheats for a GameShark 1.99 list.");
                if (WriteName(ms, g.Name, g.RomName, format, "game")[0] == 0xFF)
                    throw new SharkException($"\"{g.Name}\": a game name cannot start with \"INFINITE\" in a 1.99 list (FFh ends the list).");
                ms.WriteByte((byte)('0' + cheats.Count));
                ms.WriteByte((byte)('0' + masterCodes.Count));
                if (masterCodes.Count > 0) Pad();
                Codes(masterCodes);
                foreach (var c in cheats)
                {
                    if (c.Codes.Count > 0xCF) throw new SharkException($"\"{g.Name}\" / \"{c.Name}\" has too many codes for a 1.99 list.");
                    WriteName(ms, c.Name, c.RomName, format, "cheat");
                    ms.WriteByte((byte)('0' + c.Codes.Count));
                    ms.WriteByte((byte)(c.On ? '1' : '0'));
                    if (c.Codes.Count > 0) Pad();
                    Codes(c.Codes);
                }
            }
        }
        return ms.ToArray();
    }

    private static byte[] WriteName(MemoryStream ms, string name, RawName? raw, ListFormat format, string what)
    {
        byte[] bytes;
        if (raw is not null && raw.Format == format && raw.Text == name) bytes = raw.Bytes;
        else
        {
            if (name.Length == 0) throw new SharkException($"A {what} name cannot be empty.");
            bytes = NameCodec.Encode(format == ListFormat.V1 ? name.ToUpperInvariant() : name, format);
            if (!NameCodec.FitsLength(name, format, out var tooLong)) throw new SharkException($"The {what} name {tooLong}");
        }
        ms.Write(bytes);
        ms.WriteByte(0);
        return bytes;
    }

    /// <summary>Reads name bytes up to 00h (at most 255, within the limit); null when there is no proper name.</summary>
    private static byte[]? ReadName(byte[] d, ref int p, int limit)
    {
        int start = p;
        while (p < limit && d[p] != 0)
        {
            if (p - start >= 255) return null;
            p++;
        }
        if (p >= limit || p == start) return null;
        var name = d[start..p];
        p++;                                          // the 00h
        return name;
    }

    private static string Name(byte[] raw, ListFormat f, out RawName rawName)
    {
        var text = NameCodec.Decode(raw, f);
        rawName = new RawName(text, raw, f);
        return text;
    }

    /// <summary>Strict V2 parse of [start, limit); null when the bytes are not such a list.</summary>
    internal static CheatList? TryParseV2(byte[] d, int start, int limit, bool requireGames, out int end)
    {
        end = start;
        if (start + 4 > limit) return null;
        long count = (long)d[start] << 24 | (long)d[start + 1] << 16 | (long)d[start + 2] << 8 | d[start + 3];
        if (count > 4000 || (requireGames && count == 0)) return null;
        var list = new CheatList { Format = ListFormat.V2 };
        int p = start + 4;
        for (int g = 0; g < count; g++)
        {
            var title = ReadName(d, ref p, limit);
            if (title is null || p >= limit) return null;
            if (g == 0 && requireGames && !title.All(b => NameCodec.IsPlainByte(b, ListFormat.V2))) return null;   // ROM search: plain first title
            var game = new CheatGame(Name(title, ListFormat.V2, out var rt)) { RomName = rt };
            int cheats = d[p++];
            for (int c = 0; c < cheats; c++)
            {
                var name = ReadName(d, ref p, limit);
                if (name is null || p >= limit) return null;
                int flags = d[p++];
                int n = flags & 0x7F;
                if (p + n * 6 > limit) return null;
                var cheat = new Cheat(Name(name, ListFormat.V2, out var rc)) { RomName = rc, On = (flags & 0x80) != 0 };
                for (int k = 0; k < n; k++, p += 6)
                    cheat.Codes.Add(new CheatCode((uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]), (ushort)(d[p + 4] << 8 | d[p + 5])));
                game.Cheats.Add(cheat);
            }
            list.Games.Add(game);
        }
        list.Terminator = p < limit && d[p] == 0;
        end = list.Terminator ? p + 1 : p;
        return list;
    }

    /// <summary>Strict V1 parse from <paramref name="start"/> up to the first FFh game; null when it is not such a list.</summary>
    internal static CheatList? TryParseV1(byte[] d, int start, int limit, out int end)
    {
        end = start;
        var list = new CheatList { Format = ListFormat.V1, Terminator = false };
        int p = start;
        bool Pad()
        {
            while ((p - start) % 4 != 0)
            {
                if (p >= limit || d[p] != 0) return false;
                p++;
            }
            return true;
        }
        bool Codes(int n, List<CheatCode> into)
        {
            if (n > 0 && !Pad()) return false;
            if (p + n * 8 > limit) return false;
            for (int k = 0; k < n; k++, p += 8)
            {
                if (d[p + 6] != 0 || d[p + 7] != 0) return false;
                into.Add(new CheatCode((uint)(d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24), (ushort)(d[p + 4] | d[p + 5] << 8)));
            }
            return true;
        }
        while (true)
        {
            if (p >= limit) return null;
            if (d[p] == 0xFF) break;                       // erased flash: end of the list
            var title = ReadName(d, ref p, limit);
            if (title is null || p + 2 > limit) return null;
            if (list.Games.Count == 0 && title.Any(b => b is < 0x20 or > 0x7E)) return null;
            int cheats = d[p] - '0', masters = d[p + 1] - '0';
            if (cheats < 0 || masters is < 0 or > 9) return null;
            p += 2;
            var game = new CheatGame(Name(title, ListFormat.V1, out var rt)) { RomName = rt };
            if (masters > 0)
            {
                var master = new Cheat("Master Code") { IsMaster = true };
                if (!Codes(masters, master.Codes)) return null;
                game.Cheats.Add(master);
            }
            for (int c = 0; c < cheats; c++)
            {
                var name = ReadName(d, ref p, limit);
                if (name is null || p + 2 > limit) return null;
                int n = d[p] - '0';
                byte on = d[p + 1];
                if (n < 0 || on is not ((byte)'0' or (byte)'1')) return null;
                p += 2;
                var cheat = new Cheat(Name(name, ListFormat.V1, out var rc)) { RomName = rc, On = on == '1' };
                if (!Codes(n, cheat.Codes)) return null;
                game.Cheats.Add(cheat);
            }
            list.Games.Add(game);
        }
        if (list.Games.Count == 0) return null;
        end = p;
        return list;
    }

    // ---------------------------------------------------------------- GSPro text file

    /// <summary>
    /// Reads a code list text file as GSPro writes it ("Download Codes") and compiles it:
    /// <code>
    /// ; comment
    /// "GAME NAME"
    /// "Cheat name"          (" .off" after the quote: not on by default)
    /// 80012345 FFFF
    /// .end                  (after the last cheat of a game)
    /// </code>
    /// A cheat " .master" holds the master codes of a GameShark 1.99 list.
    /// </summary>
    public static CheatList ParseText(string text)
    {
        var list = new CheatList();
        CheatGame? game = null;
        Cheat? cheat = null;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith(';'))
            {
                if (line.StartsWith(";Format V1", StringComparison.OrdinalIgnoreCase)) list.Format = ListFormat.V1;
                continue;
            }
            string Where() => $"line {i + 1}";
            if (line.StartsWith('.'))
            {
                var word = line.ToLowerInvariant();
                if (word == ".end") { game = null; cheat = null; continue; }
                if (word == ".stop") break;
                throw new FormatException($"Unknown command \"{line}\" ({Where()}).");
            }
            if (CheatCode.TryParse(line, out var code))
            {
                if (cheat is null) throw new FormatException($"A code without a cheat name ({Where()}).");
                if (cheat.Codes.Count >= MaxCodes) throw new FormatException($"More than {MaxCodes} codes in \"{cheat.Name}\" ({Where()}).");
                cheat.Codes.Add(code);
                continue;
            }

            // a name: "text" with optional flags after the closing quote
            string name, rest = "";
            if (line.StartsWith('"'))
            {
                int close = line.LastIndexOf('"');
                if (close <= 0) throw new FormatException($"Missing closing quote ({Where()}).");
                name = line[1..close];
                rest = line[(close + 1)..].Trim().ToLowerInvariant();
            }
            else
            {
                name = line;
            }
            if (name.Length == 0) throw new FormatException($"Empty name ({Where()}).");
            name = NameCodec.ShowSymbols(name);
            if (!NameCodec.IsValid(name, ListFormat.V2, out var error)) throw new FormatException($"{error} ({Where()})");
            if (game is null)
            {
                if (rest.Length > 0) throw new FormatException($"A game cannot be on or off ({Where()}).");
                game = new CheatGame(name);
                list.Games.Add(game);
                cheat = null;
                continue;
            }
            if (game.Cheats.Count >= MaxCheats) throw new FormatException($"More than {MaxCheats} cheats in \"{game.Name}\" ({Where()}).");
            cheat = new Cheat(name);
            foreach (var flag in rest.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (flag == ".off") cheat.On = false;
                else if (flag == ".master") cheat.IsMaster = true;
                else throw new FormatException($"Unknown flag \"{flag}\" ({Where()}).");
            }
            game.Cheats.Add(cheat);
        }
        return list;
    }

    public static CheatList LoadText(string path) => ParseText(FromFileBytes(File.ReadAllBytes(path)));

    /// <summary>
    /// Text files are one byte per character, like GSPro writes them: Latin-1, except that bytes A1h..DFh are
    /// half-width katakana (as in Shift-JIS; names cannot hold Latin-1 letters, so nothing else uses them), and
    /// the button symbols are their font bytes (9Ch triangle, 9Eh square, see <see cref="NameCodec.Symbols"/>).
    /// </summary>
    public static string FromFileBytes(byte[] bytes)
    {
        var chars = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            var sym = Array.Find(NameCodec.Symbols, s => s.Byte == bytes[i]);
            chars[i] = bytes[i] is >= 0xA1 and <= 0xDF ? (char)(bytes[i] - 0xA1 + 0xFF61) : sym.Char != 0 ? sym.Char : (char)bytes[i];
        }
        return new string(chars);
    }

    public static byte[] ToFileBytes(string text)
    {
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            var sym = Array.Find(NameCodec.Symbols, s => s.Char == c);
            bytes[i] = c is >= '｡' and <= 'ﾟ' ? (byte)(c - 0xFF61 + 0xA1) : sym.Char != 0 ? sym.Byte : c <= 0xFF ? (byte)c : (byte)'?';
        }
        return bytes;
    }

    /// <summary>The list as GSPro's "Download Codes" writes it (CRLF, one byte per character, see <see cref="FromFileBytes"/>).</summary>
    public string ToText()
    {
        const string nl = "\r\n";
        var sb = new StringBuilder();
        sb.Append(";------------------------------------").Append(nl);
        sb.Append($";{Games.Count} Games in list").Append(nl);
        sb.Append(";------------------------------------").Append(nl);
        if (Format == ListFormat.V1) sb.Append(";Format V1 (GameShark 1.99 ROM)").Append(nl);
        sb.Append(nl);
        foreach (var g in Games)
        {
            sb.Append(";------------------------------").Append(nl);
            sb.Append('"').Append(g.Name).Append('"').Append(nl).Append(nl);
            foreach (var c in g.Cheats)
            {
                sb.Append('"').Append(c.Name).Append('"');
                if (!c.On) sb.Append(" .off");
                if (c.IsMaster) sb.Append(" .master");
                sb.Append(nl);
                foreach (var code in c.Codes) sb.Append(code.ToString()).Append(nl);
                sb.Append(nl);
            }
            sb.Append(".end").Append(nl);
        }
        return sb.ToString();
    }

    public void SaveText(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ToFileBytes(ToText()));
        File.Move(tmp, path, overwrite: true);
    }
}
