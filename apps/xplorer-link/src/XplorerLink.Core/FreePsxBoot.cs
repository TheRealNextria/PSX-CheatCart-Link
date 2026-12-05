using System.Text.RegularExpressions;

namespace XplorerLink;

/// <summary>
/// A FreePSXBoot memory card image that fits one BIOS. <see cref="Slot"/> is the slot the card must be in
/// when the PS1 boots from it (not the slot it is written in).
/// </summary>
public sealed record FreePsxBootImage(string Path, string Build, string BiosVersion, string BiosDate, string Region, uint Crc, int Slot)
{
    /// <summary>"3.0 E  1997-01-06  (d786f0b9)": one line per BIOS.</summary>
    public string BiosLabel => $"{BiosVersion} {Region}  {BiosDate}  ({Crc:x8})";
}

/// <summary>
/// Picks the FreePSXBoot memory card image for the console's BIOS. The images are named like
/// "freepsxboot-unirom-fastload-20220919-bios-3.0-1997-01-06-E-d786f0b9-slot2.mcd": build date, BIOS
/// version, BIOS date, region, the CRC-32 of the whole BIOS and the slot the card must be in.
/// Matching on the CRC-32 is exact: it needs the whole BIOS read (512 KB).
/// </summary>
public static class FreePsxBoot
{
    private static readonly Regex Name = new(
        @"(?<build>\d{8})-bios-(?<ver>\d+\.\d+)-(?<date>\d{4}-\d\d-\d\d)-(?<region>[A-Z])-(?<crc>[0-9a-fA-F]{8})-slot(?<slot>[12])\.mcd$",
        RegexOptions.IgnoreCase);

    /// <summary>All images in the folder and its subfolders, newest build first.</summary>
    public static List<FreePsxBootImage> All(string folder)
    {
        var list = new List<FreePsxBootImage>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.mcd", SearchOption.AllDirectories))
        {
            var m = Name.Match(Path.GetFileName(path));
            if (!m.Success || new FileInfo(path).Length != MemoryCard.CardSize) continue;
            list.Add(new FreePsxBootImage(path, m.Groups["build"].Value, m.Groups["ver"].Value, m.Groups["date"].Value,
                m.Groups["region"].Value.ToUpperInvariant(), Convert.ToUInt32(m.Groups["crc"].Value, 16),
                int.Parse(m.Groups["slot"].Value)));
        }
        return list.OrderByDescending(i => i.Build, StringComparer.Ordinal).ThenBy(i => i.Slot).ToList();
    }

    /// <summary>All images in the folder for this BIOS CRC-32, newest build first.</summary>
    public static List<FreePsxBootImage> Find(string folder, uint biosCrc) =>
        All(folder).Where(i => i.Crc == biosCrc).ToList();

    /// <summary>
    /// The images in the folder that start with these bytes (the card's first frames: directory and frame 16,
    /// where the images for each BIOS and slot differ). Several builds may share them.
    /// </summary>
    public static List<FreePsxBootImage> Identify(string folder, ReadOnlySpan<byte> head)
    {
        var found = new List<FreePsxBootImage>();
        var buffer = new byte[head.Length];
        foreach (var image in All(folder))
        {
            using var file = File.OpenRead(image.Path);
            file.ReadExactly(buffer);
            if (head.SequenceEqual(buffer)) found.Add(image);
        }
        return found;
    }

    /// <summary>The newest image for this BIOS and boot slot, or null.</summary>
    public static FreePsxBootImage? Pick(IEnumerable<FreePsxBootImage> images, uint biosCrc, int bootSlot) =>
        images.Where(i => i.Crc == biosCrc && i.Slot == bootSlot)
            .OrderByDescending(i => i.Build, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>The BIOS CRC-32s the folder has images for (to say what is missing).</summary>
    public static IEnumerable<string> KnownBioses(string folder) =>
        Directory.EnumerateFiles(folder, "*.mcd", SearchOption.AllDirectories)
            .Select(p => Name.Match(Path.GetFileName(p)))
            .Where(m => m.Success)
            .Select(m => $"{m.Groups["ver"].Value} {m.Groups["region"].Value.ToUpperInvariant()} ({m.Groups["crc"].Value.ToLowerInvariant()})")
            .Distinct()
            .Order();
}
