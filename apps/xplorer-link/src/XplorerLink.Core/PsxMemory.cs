namespace XplorerLink;

/// <summary>
/// The PS1 memory map, to check an address before it goes to the cartridge.
/// Reading an address where nothing is mapped (for example 300C8789h, a cheat code
/// typed as an address) gives a bus error on the console: the Xplorer does not catch
/// it, so the console hangs until a reset.
/// </summary>
public static class PsxMemory
{
    public enum Access
    {
        None,
        ReadOnly,
        ReadWrite,
    }

    /// <summary>A memory region in physical addresses (end exclusive).</summary>
    public readonly record struct Region(string Name, uint Start, uint End, Access Access, bool Kseg1);

    // physical address ranges; Kseg1 = also reachable through A0000000h (uncached)
    private static readonly Region[] Regions =
    [
        new("RAM", 0x00000000, 0x00200000, Access.ReadWrite, true),
        new("Xplorer ROM", 0x1F000000, 0x1F080000, Access.ReadOnly, true),
        new("scratchpad", 0x1F800000, 0x1F800400, Access.ReadWrite, false),
        new("I/O ports", 0x1F801000, 0x1F803000, Access.None, true),
        new("BIOS", 0x1FC00000, 0x1FC80000, Access.ReadOnly, true),
    ];

    /// <summary>Text for the user: the address ranges that can be read.</summary>
    public const string Summary =
        "RAM 80000000h-801FFFFFh, scratchpad 1F800000h-1F8003FFh, " +
        "Xplorer ROM 1F000000h-1F07FFFFh and BIOS BFC00000h-BFC7FFFFh (both read only)";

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
                return $"The range runs past the end of the {r.Name} (ends at {VirtualEnd(address, phys, r.End):X8}h).";
            return r.Access switch
            {
                Access.None => $"{address:X8}h is in the {r.Name}. Reading there can change the hardware state, so it is blocked.",
                Access.ReadOnly when write => $"The {r.Name} is read only here (writing to it could start a flash command).",
                _ => null,
            };
        }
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
        return low < 0x200000 ? 0x80000000 | low : null;
    }

    private static uint VirtualEnd(uint address, uint phys, uint physEnd) => address + (physEnd - phys) - 1;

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
