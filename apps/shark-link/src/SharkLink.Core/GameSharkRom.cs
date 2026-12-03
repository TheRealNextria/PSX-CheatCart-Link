using System.Text;
using System.Text.RegularExpressions;

namespace SharkLink;

/// <summary>Where a GameShark release keeps its code list in the ROM.</summary>
/// <param name="Offset">start of the list in the ROM image (the V2 count header)</param>
/// <param name="End">end of the area the list may use</param>
public sealed record RomLayout(int Offset, int End, ListFormat Format, string Releases)
{
    public int Capacity => End - Offset;
}

/// <summary>A code list found in a ROM image.</summary>
public sealed record RomList(CheatList List, RomLayout Layout, int ListEnd)
{
    public int Length => ListEnd - Layout.Offset;
}

/// <summary>
/// The code list areas of the GameShark (USA) ROMs, checked against 18 dumps (1.99e to Pro 3.2):
/// <list type="table">
/// <item>1.99 (128 KB): format V1 at 1C000h, up to the 1.99 list end (erased flash)</item>
/// <item>2.0, 2.1, 2.2 (256 KB): V2 at 2C000h, area up to 3B000h</item>
/// <item>2.3, 2.4 (256 KB): V2 at 24000h</item>
/// <item>2.41, 2.42 (256 KB), Pro 3.0 / 3.1 / 3.2 (384 KB): V2 at 1F000h, area up to 34000h (86016 bytes, GSPro's limit)</item>
/// <item>Pro 3.2 in a 512 KB chip: V2 at 5F000h (the 384 KB image in the upper part)</item>
/// </list>
/// The area ends were taken from the first data after the list area in the dumps.
/// Some dumps hold old list data after the counted games (2.0 "special", 2.1 .rom); it is left as it is.
/// </summary>
public static class GameSharkRom
{
    public static readonly RomLayout[] Layouts =
    [
        new(0x1F000, 0x34000, ListFormat.V2, "2.41, 2.42, Pro 3.x"),
        new(0x5F000, 0x74000, ListFormat.V2, "Pro 3.2 (512 KB chip)"),
        new(0x24000, 0x39000, ListFormat.V2, "2.3, 2.4"),
        new(0x2C000, 0x3B000, ListFormat.V2, "2.0, 2.1, 2.2"),
        new(0x1C000, 0x20000, ListFormat.V1, "1.99"),
    ];

    /// <summary>Finds and reads the code list; null when no known layout holds one.</summary>
    public static RomList? Find(byte[] rom)
    {
        foreach (var l in Layouts)
        {
            if (l.End > rom.Length) continue;
            int end;
            var list = l.Format == ListFormat.V2
                ? CheatList.TryParseV2(rom, l.Offset, l.End, requireGames: true, out end)
                : CheatList.TryParseV1(rom, l.Offset, l.End, out end);
            if (list is not null) return new RomList(list, l, end);
        }
        return null;
    }

    /// <summary>The "Version x.y" texts in the ROM (the menu shows them), e.g. "Version 2.41, Version 3.0".</summary>
    public static string VersionText(byte[] rom)
    {
        var found = Regex.Matches(Encoding.Latin1.GetString(rom), @"Version \d\.\d+[a-z]?")
            .Select(m => m.Value).Distinct().ToList();
        return found.Count == 0 ? "unknown version" : string.Join(", ", found);
    }

    /// <summary>
    /// A copy of the ROM with the code list replaced: the new list is written at the layout's offset,
    /// the rest of the old list is set to FFh (erased). Bytes after the old list are kept, so an unchanged
    /// list gives exactly the same image.
    /// </summary>
    public static byte[] BuildImage(byte[] rom, RomList found, CheatList list)
    {
        var bytes = list.ToBytes(found.Layout.Format, terminator: found.List.Terminator);
        if (bytes.Length > found.Layout.Capacity)
            throw new SharkException($"The list is {bytes.Length:N0} bytes; this ROM has room for {found.Layout.Capacity:N0}.");
        var image = (byte[])rom.Clone();
        bytes.CopyTo(image, found.Layout.Offset);
        int newEnd = found.Layout.Offset + bytes.Length;
        if (found.Layout.Format == ListFormat.V1 && newEnd + 4 > found.Layout.End)
            throw new SharkException("A 1.99 list needs 4 erased bytes (FFh) after it.");
        for (int i = newEnd; i < found.ListEnd; i++) image[i] = 0xFF;
        if (found.Layout.Format == ListFormat.V1)
            for (int i = newEnd; i < newEnd + 4; i++) image[i] = 0xFF;   // the end marker
        return image;
    }
}
