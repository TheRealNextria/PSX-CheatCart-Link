using System.Buffers.Binary;
using System.Text;

namespace SharkLink;

/// <summary>
/// Whole-ROM images for the Datel V3 cartridges (GameShark Pro 3.x, Action Replay Pro, ...), as the
/// upgrade command 67h takes them: encrypted like GSPro's psxgs_p.enc. The Pro 3.x menu (ar3, 80092554h)
/// decrypts the image in RAM, checks "So" at 10h and flashes it (first 40000h bytes to chip 1, the rest
/// to chip 2). Decryption, on 32-bit little-endian words w[0..n-1]:
/// <list type="number">
/// <item>the first min(n, 1F40h) words go one by one through the security chip on the cartridge, which
/// swaps the nibbles of every byte and XORs the word with 9BA26DF3h (derived from 8000 known pairs);</item>
/// <item>software (800923E8h): for i = n-1 .. 1: w[i] ^= w[i-1]; then w[i] = (w[i] ^ K[i % 16]) - (K[i % 16] &amp; FFh).</item>
/// </list>
/// Checked: psxgs_p.enc decrypts to the GameShark Pro 3.2 384 KB dump and encrypts back byte for byte
/// (tools/datel_enc.py, and <see cref="SelfTest"/>).
/// </summary>
public static class DatelRom
{
    private static readonly uint[] Key =
    [
        0xACD27B21, 0xAB543673, 0xAC35D821, 0x458092D4, 0x43672D12, 0xAC427D21, 0x12654634, 0xE2DCE2B1,
        0x5654D335, 0xD1235322, 0xA2D87894, 0x45D0CCDE, 0x42D77312, 0xAC236D45, 0x1472332E, 0x8742DC4E,
    ];

    private const uint ChipXor = 0x9BA26DF3;
    private const int ChipWords = 0x1F40;

    /// <summary>The largest image the upgrade takes (two 256 KB chips).</summary>
    public const int MaxSize = 0x80000;

    /// <summary>The usual Pro 3.x image size; more needs a 512 KB cartridge.</summary>
    public const int ProSize = 0x60000;

    private static uint SwapNibbles(uint w) => (w & 0x0F0F0F0F) << 4 | (w >> 4) & 0x0F0F0F0F;

    // menu: n = len >> 2, but at most 1F40h words when len >= 1F41h
    private static int ChipCount(int bytes) => bytes > ChipWords ? ChipWords : bytes >> 2;

    public static byte[] Decrypt(byte[] data)
    {
        int n = data.Length / 4;
        var w = new uint[n];
        for (int i = 0; i < n; i++) w[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 4));
        for (int i = 0; i < ChipCount(data.Length); i++) w[i] = SwapNibbles(w[i]) ^ ChipXor;
        for (int i = n - 1; i > 0; i--) w[i] ^= w[i - 1];
        var o = (byte[])data.Clone();
        for (int i = 0; i < n; i++)
        {
            uint k = Key[i % 16];
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(i * 4), (w[i] ^ k) - (k & 0xFF));
        }
        return o;
    }

    public static byte[] Encrypt(byte[] plain)
    {
        if (plain.Length % 4 != 0) throw new SharkException("A ROM image must be a multiple of 4 bytes long.");
        int n = plain.Length / 4;
        var w = new uint[n];
        uint prev = 0;
        for (int i = 0; i < n; i++)
        {
            uint k = Key[i % 16];
            uint x = (BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(i * 4)) + (k & 0xFF)) ^ k;
            prev = i == 0 ? x : x ^ prev;
            w[i] = prev;
        }
        for (int i = 0; i < ChipCount(plain.Length); i++) w[i] = SwapNibbles(w[i] ^ ChipXor);
        var o = new byte[plain.Length];
        for (int i = 0; i < n; i++) BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(i * 4), w[i]);
        return o;
    }

    /// <summary>A plain image has "So" (from "Licensed by Sony") at 10h; the cartridge refuses anything else.</summary>
    public static bool IsPlain(byte[] image) => image.Length > 0x12 && image[0x10] == 'S' && image[0x11] == 'o';

    /// <summary>
    /// A ROM file as given: a plain dump (.bin) or an encrypted upgrade image (.enc, as psxgs_p.enc).
    /// Returns the plain image and the encrypted one to send. Throws when it is neither.
    /// </summary>
    public static (byte[] Plain, byte[] Encrypted) Load(byte[] file)
    {
        if (file.Length < 0x20000 || file.Length > MaxSize || file.Length % 4 != 0)
            throw new SharkException($"A ROM image is 128 KB to 512 KB and a multiple of 4 bytes; this file has {file.Length:N0} bytes.");
        if (IsPlain(file)) return (file, Encrypt(file));
        var plain = Decrypt(file);
        if (IsPlain(plain)) return (plain, file);
        throw new SharkException("This is not a GameShark / Action Replay ROM image: no \"Licensed by Sony\" header, " +
                                 "neither as a plain dump (.bin) nor as an encrypted upgrade file (.enc).");
    }

    /// <summary>
    /// The product name in the header, after "Licensed by Sony Computer Entertainment Inc." (2Ch): "Game Shark",
    /// "Action Replay", "EQUALIZER", ... Empty when there is none.
    /// </summary>
    public static string Brand(byte[] image)
    {
        if (image.Length < 0x80) return "";
        string head = Encoding.ASCII.GetString(image, 0x30, 0x50);
        int end = head.IndexOf(" is ", StringComparison.Ordinal);
        if (end < 0) end = head.IndexOf('\0');
        return (end < 0 ? head : head[..end]).Trim();
    }

    /// <summary>"gameshark", "actionreplay", "gamebuster", "equalizer" or "" from any name, to compare brands.</summary>
    public static string BrandKey(string name)
    {
        var s = new string(name.ToLowerInvariant().Where(char.IsLetter).ToArray());
        if (s.Contains("shark")) return "gameshark";
        if (s.Contains("replay")) return "actionreplay";
        if (s.Contains("buster")) return "gamebuster";
        if (s.Contains("equalizer")) return "equalizer";
        return "";
    }

    /// <summary>True when the image holds data after 384 KB (not just 00h / FFh fill): it needs a 512 KB cartridge.</summary>
    public static bool NeedsBigCart(byte[] image) =>
        image.Length > ProSize && image.AsSpan(ProSize).IndexOfAnyExcept((byte)0x00, (byte)0xFF) >= 0;

    /// <summary>Encrypt and decrypt a pseudo-random image and compare (for the CLI test).</summary>
    public static bool SelfTest()
    {
        var r = new Random(1);
        var a = new byte[0x20000];
        r.NextBytes(a);
        return Decrypt(Encrypt(a)).AsSpan().SequenceEqual(a);
    }
}
