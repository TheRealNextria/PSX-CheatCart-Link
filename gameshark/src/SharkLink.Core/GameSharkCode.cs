namespace SharkLink;

/// <summary>One memory write: little-endian bytes at a RAM address.</summary>
public readonly record struct MemoryWrite(uint Address, byte[] Data)
{
    public override string ToString() => $"{Address:X8} <- {Convert.ToHexString(Data)}";
}

public enum CompareOp
{
    Equal,
    NotEqual,
    Less,
    Greater,
}

/// <summary>A condition from a Dx (16 bit) or Ex (8 bit) code; it applies to the next code.</summary>
public readonly record struct PokeCondition(uint Address, ushort Value, CompareOp Op, SearchSize Size)
{
    public bool Holds(uint now) => Op switch
    {
        CompareOp.Equal => now == Value,
        CompareOp.NotEqual => now != Value,
        CompareOp.Less => now < Value,
        _ => now > Value,
    };
}

/// <summary>A write, done only when all its conditions hold (read just before).</summary>
public sealed record PokeStep(MemoryWrite Write, IReadOnlyList<PokeCondition> Conditions);

/// <summary>
/// PlayStation GameShark code types (GameShark / Action Replay V3). Used for the "Decoded" view in
/// Edit Cheats and to try a cheat once from the PC ("Test now").
/// </summary>
public static class GameSharkCode
{
    /// <summary>A short description of a code line.</summary>
    public static string Describe(CheatCode c)
    {
        uint a = 0x80000000 | (c.Address & 0x00FFFFFF);
        int type = (int)(c.Address >> 24);
        return type switch
        {
            0x80 => $"write 16 bit {c.Value:X4} at {a:X8}",
            0x30 => $"write 8 bit {c.Value & 0xFF:X2} at {a:X8}",
            0x10 => $"add {c.Value} to 16 bit at {a:X8}",
            0x11 => $"subtract {c.Value} from 16 bit at {a:X8}",
            0x20 => $"add {c.Value & 0xFF} to 8 bit at {a:X8}",
            0x21 => $"subtract {c.Value & 0xFF} from 8 bit at {a:X8}",
            0xD0 => $"if 16 bit at {a:X8} = {c.Value:X4}",
            0xD1 => $"if 16 bit at {a:X8} <> {c.Value:X4}",
            0xD2 => $"if 16 bit at {a:X8} < {c.Value:X4}",
            0xD3 => $"if 16 bit at {a:X8} > {c.Value:X4}",
            0xE0 => $"if 8 bit at {a:X8} = {c.Value & 0xFF:X2}",
            0xE1 => $"if 8 bit at {a:X8} <> {c.Value & 0xFF:X2}",
            0xE2 => $"if 8 bit at {a:X8} < {c.Value & 0xFF:X2}",
            0xE3 => $"if 8 bit at {a:X8} > {c.Value & 0xFF:X2}",
            0xD4 => $"if buttons = {c.Value:X4}: next code",
            0xD5 => $"if buttons = {c.Value:X4}: all codes on",
            0xD6 => $"if buttons = {c.Value:X4}: all codes off",
            0x50 => $"repeat next code {(c.Address >> 8) & 0xFF} times, address +{c.Address & 0xFF:X2}h, value +{c.Value:X4}h",
            0xC0 => $"activate all codes when 16 bit at {a:X8} = {c.Value:X4}",
            0xC1 => $"delay all codes ({c.Value} units)",
            0xC2 => $"copy {c.Value} bytes from {a:X8} (to the address of the next code)",
            0x1F => $"write to the cartridge area ({c.Address:X8})",
            _ => "unknown code type",
        };
    }

    /// <summary>
    /// Turns the codes into writes, to try a cheat once from the PC. Supported: 80 / 30 writes,
    /// D0..D3 / E0..E3 conditions (for the next code) and the 50 repeater. Returns null with
    /// <paramref name="error"/> set for anything else.
    /// </summary>
    public static List<PokeStep>? ToSteps(IEnumerable<CheatCode> codes, out string? error)
    {
        var steps = new List<PokeStep>();
        var pending = new List<PokeCondition>();
        var list = codes.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var code = list[i];
            int type = (int)(code.Address >> 24);
            uint address = 0x80000000 | (code.Address & 0x00FFFFFF);
            switch (type)
            {
                case 0x80:
                case 0x30:
                {
                    var size = type == 0x80 ? SearchSize.Word : SearchSize.Byte;
                    if (Add(code, address, code.Value, size) is { } bad) { error = bad; return null; }
                    break;
                }
                case >= 0xD0 and <= 0xD3:
                case >= 0xE0 and <= 0xE3:
                {
                    var size = type >= 0xE0 ? SearchSize.Byte : SearchSize.Word;
                    if (PsxMemory.Check(address, (int)size, write: false) is { } badRead) { error = $"{code}: {badRead}"; return null; }
                    pending.Add(new PokeCondition(address, size == SearchSize.Byte ? (ushort)(code.Value & 0xFF) : code.Value,
                        (CompareOp)(type & 0x0F), size));
                    break;
                }
                case 0x50 when i + 1 < list.Count:
                {
                    var next = list[++i];
                    int nextType = (int)(next.Address >> 24);
                    if (nextType is not (0x80 or 0x30)) { error = $"{next}: the 50 repeater can only be tested with an 80 or 30 code after it."; return null; }
                    int count = (int)((code.Address >> 8) & 0xFF);
                    uint step = code.Address & 0xFF;
                    var size = nextType == 0x80 ? SearchSize.Word : SearchSize.Byte;
                    uint a = 0x80000000 | (next.Address & 0x00FFFFFF);
                    uint v = next.Value;
                    var conditions = pending.ToArray();
                    pending.Clear();
                    for (int k = 0; k < count; k++)
                    {
                        pending.AddRange(conditions);
                        if (Add(next, a, (ushort)v, size) is { } bad) { error = bad; return null; }
                        a += step;
                        v += code.Value;
                    }
                    break;
                }
                default:
                    error = $"{code}: {Describe(code)} cannot be tested from the PC (only 80/30 writes, Dx/Ex conditions and 50 repeaters).";
                    return null;
            }
        }
        if (pending.Count > 0)
        {
            error = "The last code is a condition without a code after it.";
            return null;
        }
        if (steps.Count == 0)
        {
            error = "This cheat has no codes to write.";
            return null;
        }
        error = null;
        return steps;

        string? Add(CheatCode code, uint address, ushort value, SearchSize size)
        {
            if (PsxMemory.Check(address, (int)size, write: true) is { } bad) return $"{code}: {bad}";
            steps.Add(new PokeStep(new MemoryWrite(address, Bytes(value, size)), pending.ToArray()));
            pending.Clear();
            return null;
        }
    }

    /// <summary>Little-endian bytes of <paramref name="value"/> for a value of <paramref name="size"/>.</summary>
    public static byte[] Bytes(uint value, SearchSize size)
    {
        var data = new byte[(int)size];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(value >> (8 * i));
        return data;
    }

    /// <summary>Reads a little-endian value of <paramref name="size"/> bytes at <paramref name="offset"/>.</summary>
    public static uint Value(ReadOnlySpan<byte> data, int offset, SearchSize size)
    {
        uint v = 0;
        for (int i = 0; i < (int)size; i++) v |= (uint)data[offset + i] << (8 * i);
        return v;
    }
}
