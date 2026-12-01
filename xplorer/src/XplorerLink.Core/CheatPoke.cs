namespace XplorerLink;

/// <summary>One memory write: little-endian bytes at a RAM address.</summary>
public readonly record struct MemoryWrite(uint Address, byte[] Data)
{
    public override string ToString() => $"{Address:X8} <- {Convert.ToHexString(Data)}";
}

/// <summary>A 16-bit condition from a 7x (equal) or 9x (not equal) code.</summary>
public readonly record struct PokeCondition(uint Address, ushort Value, bool Equal)
{
    public bool Holds(ushort now) => (now == Value) == Equal;
}

/// <summary>A write, done only when all its conditions hold (read just before).</summary>
public sealed record PokeStep(MemoryWrite Write, IReadOnlyList<PokeCondition> Conditions);

/// <summary>
/// Turns Xplorer cheat codes into memory writes, to try a cheat once from the PC ("Test now")
/// before it is uploaded. Encrypted codes (keys 4-7) are decrypted first (<see cref="XplorerCode"/>).
/// Supported after decryption: <c>30aaaaaa 00dd</c> (8 bit), <c>80aaaaaa dddd</c> (16 bit),
/// <c>00aaaaaa dddd</c> (32 bit) and the conditions <c>70</c> / <c>90</c> (16-bit compare,
/// applies to the next code).
/// </summary>
public static class CheatPoke
{
    /// <summary>Returns the steps, or null with <paramref name="error"/> set.</summary>
    public static List<PokeStep>? ToSteps(IEnumerable<CheatCode> codes, out string? error)
    {
        var steps = new List<PokeStep>();
        var pending = new List<PokeCondition>();
        foreach (var stored in codes)
        {
            if (stored.IsNoCode) continue;
            if (XplorerCode.Decrypt(stored) is not { } code)
            {
                error = $"{stored} uses encryption type {XplorerCode.Key(stored)}, which is not known; it cannot be tested from the PC.";
                return null;
            }
            string shown = code == stored ? $"{stored}" : $"{stored} (= {code})";
            uint address = 0x80000000 | (code.Address & 0x00FFFFFF);
            int type = (int)(code.Address >> 28);
            int size;
            switch (type)
            {
                case 0x3: size = 1; break;
                case 0x8: size = 2; break;
                case 0x0: size = 4; break;
                case 0x7:
                case 0x9:
                    if (PsxMemory.Check(address, 2, write: false) is { } badRead)
                    {
                        error = $"{shown}: {badRead}";
                        return null;
                    }
                    pending.Add(new PokeCondition(address, code.Value, type == 0x7));
                    continue;
                default:
                    error = $"{shown}: {XplorerCode.Describe(code)} cannot be tested from the PC (only writes and 7x/9x conditions).";
                    return null;
            }
            // odd addresses are fine: SetMem copies bytes (real lists have 16-bit codes on odd addresses)
            if (PsxMemory.Check(address, size, write: true) is { } bad)
            {
                error = $"{shown}: {bad}";
                return null;
            }
            var data = Bytes(code.Value, (SearchSize)size);
            steps.Add(new PokeStep(new MemoryWrite(address, data), pending.ToArray()));
            pending.Clear();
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
