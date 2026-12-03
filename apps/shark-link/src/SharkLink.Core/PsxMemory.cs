namespace SharkLink;

/// <summary>
/// The PS1 memory map as the GameShark's memory commands (01h / 02h, in a game) can use it.
/// Reading an unmapped address gives a bus error and the console hangs, so every range is
/// checked before it goes to the cartridge.
/// </summary>
/// <remarks>
/// The cartridge itself replaces two ranges by RAM at 80010000h (found in the Pro 3.2 ROM, in-game
/// handler at 1F0070A0h): its own ROM 1F000000h..1F03FFFFh, and the kernel RAM 80000000h..8000FFFFh.
/// Those ranges are refused here, because the bytes would not be what they seem.
/// </remarks>
public static class PsxMemory
{
    public enum Access
    {
        None,
        Redirected,
        ReadOnly,
        ReadWrite,
    }

    /// <summary>A memory region in physical addresses (end exclusive).</summary>
    public readonly record struct Region(string Name, uint Start, uint End, Access Access, bool Kseg1);

    // physical address ranges; Kseg1 = also reachable through A0000000h (uncached)
    private static readonly Region[] Regions =
    [
        new("kernel RAM", 0x00000000, 0x00010000, Access.Redirected, true),
        new("RAM", 0x00010000, 0x00200000, Access.ReadWrite, true),
        new("GameShark ROM", 0x1F000000, 0x1F040000, Access.Redirected, true),
        new("GameShark ROM (upper part)", 0x1F040000, 0x1F080000, Access.ReadOnly, true),
        new("scratchpad", 0x1F800000, 0x1F800400, Access.ReadWrite, false),
        new("I/O ports", 0x1F801000, 0x1F803000, Access.None, true),
        new("BIOS", 0x1FC00000, 0x1FC80000, Access.ReadOnly, true),
    ];

    /// <summary>Text for the user: the address ranges that can be read.</summary>
    public const string Summary =
        "RAM 80010000h-801FFFFFh, scratchpad 1F800000h-1F8003FFh and BIOS BFC00000h-BFC7FFFFh (read only)";

    /// <summary>
    /// Checks <paramref name="length"/> bytes at <paramref name="address"/>. Returns null when
    /// the access is safe, otherwise the reason (English, for a message box).
    /// </summary>
    public static string? Check(uint address, int length, bool write)
    {
        if (length < 1) return "The length must be at least 1.";
        ulong last = (ulong)address + (ulong)length - 1;
        if (last > uint.MaxValue) return "The range runs past the end of the address space.";

        if (!ToPhysical(address, out uint phys, out bool kseg1) ||
            !ToPhysical((uint)last, out uint physLast, out bool kseg1Last) || kseg1 != kseg1Last ||
            physLast < phys)
            return $"{address:X8}h is not a PS1 memory address.";

        foreach (var r in Regions)
        {
            if (phys < r.Start || phys >= r.End) continue;
            if (kseg1 && !r.Kseg1) return $"The {r.Name} cannot be reached at {address:X8}h.";
            if (physLast >= r.End)
                return $"The range runs past the end of the {r.Name} (ends at {address + (r.End - phys) - 1:X8}h).";
            return r.Access switch
            {
                Access.None => $"{address:X8}h is in the {r.Name}. Reading there can change the hardware state, so it is blocked.",
                Access.Redirected => $"The GameShark does not give out its {r.Name}: it answers with RAM from 80010000h instead.",
                Access.ReadOnly when write => $"The {r.Name} is read only.",
                _ => null,
            };
        }
        // a range that starts in one region and ends in another is caught above (End check)
        return $"Nothing is mapped at {address:X8}h: the console would hang (bus error).";
    }

    /// <summary>
    /// When <paramref name="address"/> looks like a cheat code (30aaaaaa, 80aaaaaa, ...) rather
    /// than an address, the RAM address it points at; otherwise null.
    /// </summary>
    public static uint? RamAddressFromCode(uint address)
    {
        if (Check(address, 1, false) is null) return null;     // already a valid address
        uint low = address & 0x00FFFFFF;
        uint ram = 0x80000000 | low;
        return low < 0x200000 && ram != address ? ram : null;
    }

    private static bool ToPhysical(uint address, out uint phys, out bool kseg1)
    {
        kseg1 = false;
        switch (address >> 29)
        {
            case 4: phys = address - 0x80000000; return true;               // KSEG0 (cached)
            case 5: phys = address - 0xA0000000; kseg1 = true; return true; // KSEG1 (uncached)
            case 0: phys = address; return true;                            // KUSEG, low 512 MB
            default: phys = 0; return false;                                // rest of KUSEG, KSEG2
        }
    }
}
