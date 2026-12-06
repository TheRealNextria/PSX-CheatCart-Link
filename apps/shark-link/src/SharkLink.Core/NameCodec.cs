using System.Text;

namespace SharkLink;

/// <summary>The two code list formats found in GameShark ROMs.</summary>
public enum ListFormat
{
    /// <summary>GameShark 1.99: ASCII digit counts, codes as 8 bytes little endian, 4-byte aligned, upper case names.</summary>
    V1,

    /// <summary>GameShark 2.x / Pro 3.x and the cartridge's PC transfer: count32 header, codes as 6 bytes big endian.</summary>
    V2,
}

/// <summary>
/// Names in the code list: printable ASCII plus word tokens (bytes F6h..FFh, or F9h..FFh on 1.99), and in V2
/// half-width katakana (A1h..DFh, Japanese Pro Action Replay 3), and the PlayStation button symbols of the
/// cartridge font (9Ch triangle, 9Eh square; X is written as the letter). Other bytes are written as "{9D}" in
/// text, and so is "{" itself; "{9C}" / "{9E}" are still read.
/// </summary>
public static class NameCodec
{
    /// <summary>GSPro's table (0x41d1a0): token byte and the text it stands for, spaces included.</summary>
    private static readonly (byte Token, string Text)[] V2Tokens =
    [
        (0xFF, "Infinite "), (0xFE, "Always "), (0xFD, "Player "), (0xFC, "Unlimited "), (0xFB, "Activate "),
        (0xFA, "Health"), (0xF9, "Energy"), (0xF8, "Lives"), (0xF7, "Have "), (0xF6, "Key"),
    ];

    /// <summary>GameShark 1.99 (found by matching its names to the 2.0 list).</summary>
    private static readonly (byte Token, string Text)[] V1Tokens =
    [
        (0xFF, "INFINITE "), (0xFE, "HEALTH"), (0xFD, "TEAM"), (0xFC, "HAVE "), (0xFB, "UNLIMITED "),
        (0xFA, "MAXIMUM "), (0xF9, "MISSILES"),
    ];

    /// <summary>Button symbols in the cartridge font and the character shown for them.</summary>
    public static readonly (byte Byte, char Char)[] Symbols = [(0x9C, '△'), (0x9E, '□')];   // triangle, square

    private static int SymbolChar(byte b) => Array.FindIndex(Symbols, s => s.Byte == b) is var i and >= 0 ? Symbols[i].Char : -1;
    private static int SymbolByte(char c) => Array.FindIndex(Symbols, s => s.Char == c) is var i and >= 0 ? Symbols[i].Byte : -1;

    /// <summary>Replaces "{9C}" / "{9E}" in a typed or loaded name with the button symbols.</summary>
    public static string ShowSymbols(string name)
    {
        foreach (var (b, c) in Symbols)
            name = name.Replace($"{{{b:X2}}}", c.ToString(), StringComparison.OrdinalIgnoreCase);
        return name;
    }

    private static (byte Token, string Text)[] Tokens(ListFormat f) => f == ListFormat.V1 ? V1Tokens : V2Tokens;

    // longest first, so "Infinite " wins over shorter words at the same place
    private static readonly (byte Token, string Text)[] V2ByLength = [.. V2Tokens.OrderByDescending(t => t.Text.Length)];
    private static readonly (byte Token, string Text)[] V1ByLength = [.. V1Tokens.OrderByDescending(t => t.Text.Length)];

    /// <summary>
    /// Half-width katakana (JIS X 0201 A1h..DFh = U+FF61..U+FF9F), used by the Japanese Pro Action Replay 3 list.
    /// V2 only; the 1.99 list has no such names.
    /// </summary>
    private const int KanaFirst = 0xA1, KanaLast = 0xDF, KanaUnicode = 0xFF61 - KanaFirst;

    /// <summary>True for a name byte that is plain text (printable ASCII or, in V2, half-width katakana).</summary>
    public static bool IsPlainByte(byte b, ListFormat format) =>
        b is >= 0x20 and < 0x7F || (format == ListFormat.V2 && b is >= KanaFirst and <= KanaLast);

    public static string Decode(ReadOnlySpan<byte> raw, ListFormat format)
    {
        var tokens = Tokens(format);
        var sb = new StringBuilder(raw.Length + 16);
        foreach (var b in raw)
        {
            int t = Array.FindIndex(tokens, x => x.Token == b);
            if (t >= 0) sb.Append(tokens[t].Text);
            else if (format == ListFormat.V2 && b is >= KanaFirst and <= KanaLast) sb.Append((char)(b + KanaUnicode));
            else if (SymbolChar(b) is var sym and >= 0) sb.Append((char)sym);
            else if (b is >= 0x20 and < 0x7F && b != '{') sb.Append((char)b);
            else sb.Append('{').Append(b.ToString("X2")).Append('}');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Encodes a name with the tokens (longest match first at each position, case-sensitive).
    /// Throws for characters the cartridge cannot show.
    /// </summary>
    public static byte[] Encode(string name, ListFormat format)
    {
        var tokens = format == ListFormat.V1 ? V1ByLength : V2ByLength;
        var bytes = new List<byte>(name.Length);
        int i = 0;
        while (i < name.Length)
        {
            if (name[i] == '{' && i + 3 < name.Length && name[i + 3] == '}' &&
                byte.TryParse(name.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var esc))
            {
                if (esc == 0) throw new SharkException($"\"{name}\": {{00}} cannot be used in a name.");
                bytes.Add(esc);
                i += 4;
                continue;
            }
            bool matched = false;
            foreach (var (token, text) in tokens)
            {
                if (string.CompareOrdinal(name, i, text, 0, text.Length) == 0 && i + text.Length <= name.Length)
                {
                    bytes.Add(token);
                    i += text.Length;
                    matched = true;
                    break;
                }
            }
            if (matched) continue;
            char c = name[i];
            if (format == ListFormat.V2 && c >= KanaFirst + KanaUnicode && c <= KanaLast + KanaUnicode)
            {
                bytes.Add((byte)(c - KanaUnicode));
                i++;
                continue;
            }
            if (SymbolByte(c) is var symbol and >= 0)
            {
                bytes.Add((byte)symbol);
                i++;
                continue;
            }
            if (c is < ' ' or > '~' || c == '{')
                throw new SharkException($"\"{name}\": the character '{c}' cannot be shown by the GameShark (use {{XX}} for a raw byte).");
            bytes.Add((byte)c);
            i++;
        }
        return [.. bytes];
    }

    /// <summary>True when the text can be encoded.</summary>
    /// <summary>
    /// Longest game or cheat name (in bytes, so a token or {xx} counts as one) in the V2 lists: every Datel ROM
    /// from GameShark 2.0 to Pro 3.2 (and the Action Replay / Game Buster / PAR3 lists) stops at exactly 30,
    /// with many names of 30. Only the V1 list of the GameShark 1.99 has longer ones.
    /// </summary>
    public const int MaxLength = 30;

    /// <summary>Checks the length limit (<see cref="MaxLength"/>, V2 only); call after <see cref="IsValid"/>.</summary>
    public static bool FitsLength(string name, ListFormat format, out string? error)
    {
        int n = format == ListFormat.V2 ? Encode(name, format).Length : 0;
        error = n > MaxLength
            ? $"\"{name}\" is {n} characters long; the GameShark shows names of at most {MaxLength} characters."
            : null;
        return error is null;
    }

    public static bool IsValid(string name, ListFormat format, out string? error)
    {
        try
        {
            Encode(name, format);
            error = null;
            return true;
        }
        catch (SharkException e)
        {
            error = e.Message;
            return false;
        }
    }
}
