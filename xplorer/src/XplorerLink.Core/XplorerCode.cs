namespace XplorerLink;

/// <summary>
/// Xplorer code encryption. The second hex digit of a code holds the encryption key (bits 0-2)
/// and the "default off" flag (bit 3); the first digit is the code type. Decryption as documented
/// in psx-spx ("Cheat Devices - Xplorer Cheat Code and ROM-Image Decryption"): keys 0 and 4-7
/// are known, keys 1-3 are not. Only decryption is known, so stored codes are never changed.
/// </summary>
public static class XplorerCode
{
    /// <summary>The encryption key of a code (0 = plain).</summary>
    public static int Key(CheatCode code) => (int)(code.Address >> 24) & 0x07;

    /// <summary>The plain code, or null for keys 1-3 (algorithm unknown). The flag in bit 3 is kept.</summary>
    public static CheatCode? Decrypt(CheatCode code)
    {
        if (code.IsNoCode) return code;
        var x = new byte[]
        {
            (byte)(code.Address >> 24), (byte)(code.Address >> 16), (byte)(code.Address >> 8), (byte)code.Address,
            (byte)(code.Value >> 8), (byte)code.Value,
        };
        int key = x[0] & 0x07;
        x[0] ^= (byte)key;
        switch (key)
        {
            case 0:
                break;
            case 4:
                x[1] ^= 0x25;
                x[2] ^= (byte)(0xFA + (x[1] & 0x11));
                x[3] ^= (byte)(0xC0 + (x[2] & 0x11) + (x[1] ^ 0x12));
                x[4] ^= (byte)(0x7E + (x[3] & 0x11) + (x[2] ^ 0x12) + x[1]);
                x[5] ^= (byte)(0x26 + (x[4] & 0x11) + (x[3] ^ 0x12) + x[2] + x[1]);
                break;
            case 5:
                x[1] += 0x57;
                x[2] += 0x42;
                x[3] += 0x31;
                x[4] += 0x32;
                x[5] += 0x33;
                break;
            case 6:
                for (int i = 1; i <= 5; i++) x[i] = (byte)((x[i] + 0xAB) ^ i);
                break;
            case 7:
                x[5] += 0xCB;
                x[4] += (byte)(0xCB + (x[5] & 0x73));
                x[3] += (byte)(0x5A + (x[4] & 0x73) - (x[5] ^ 0x90));
                x[2] += (byte)(0x16 + (x[3] & 0x73) - (x[4] ^ 0x90) + x[5]);
                x[1] += (byte)(0xF5 + (x[2] & 0x73) - (x[3] ^ 0x90) + x[4] + x[5]);
                break;
            default:
                return null;
        }
        return new CheatCode(
            (uint)(x[0] << 24 | x[1] << 16 | x[2] << 8 | x[3]),
            (ushort)(x[4] << 8 | x[5]));
    }

    /// <summary>A short description of a plain (decrypted) code.</summary>
    public static string Describe(CheatCode plain)
    {
        if (plain.IsNoCode) return "no code";
        int type = (int)(plain.Address >> 28);
        string off = (plain.Address & 0x08000000) != 0 ? ", off" : "";
        string text = type switch
        {
            0x3 => "8-bit write",
            0x8 => "16-bit write",
            0x0 => "32-bit write",
            0x7 => "if equal, next code",
            0x9 => "if not equal, next",
            0x4 => "slow motion",
            0x5 => "write a block of bytes",
            0x6 => "hardware breakpoint",
            0xB or 0x1 => "slide code",
            0xF => "activator",
            _ => "unknown type",
        };
        return text + off;
    }
}
