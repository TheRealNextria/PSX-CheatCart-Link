using System.Text;
using System.Text.RegularExpressions;

namespace SharkLink;

/// <summary>The PS1 BIOS as read from the console: version, date and region.</summary>
public sealed record BiosInfo(string Version, string Date, string Region, string VersionText)
{
    /// <summary>
    /// The date in the version text ("01/06/97" -> 1997-01-06), else <see cref="Date"/>. BIOS 3.0 E has
    /// the 2.2 date (1995-12-04) at BFC00100h; FreePSXBoot names its images after the text date.
    /// </summary>
    public string TextDate
    {
        get
        {
            var m = Regex.Match(VersionText, @"(\d\d)/(\d\d)/(\d\d)");
            if (!m.Success) return Date;
            int yy = int.Parse(m.Groups[3].Value);
            return $"{(yy < 90 ? 2000 : 1900) + yy}-{m.Groups[1].Value}-{m.Groups[2].Value}";
        }
    }

    public override string ToString() =>
        $"{Version}{(Region.Length > 0 ? " " + Region : "")}  ({TextDate})";
}

/// <summary>
/// Identifies the PS1 BIOS (psx-spx "BIOS Versions"): the build date is at BFC00100h as a 32-bit BCD
/// value yyyymmdd; from BIOS 2.0 on, BFC7FF32h holds a text such as "System ROM Version 4.1 12/16/97 E"
/// (version, date, region A = America, E = Europe, J = Japan). BIOS 1.0 / 1.1 have no text: their date tells.
/// </summary>
public static class PsxBios
{
    public const uint Base = 0xBFC00000;
    public const int Size = 0x80000;
    public const uint DateAddress = Base + 0x100;
    public const uint TailAddress = Base + 0x7FF00;
    public const int TailLength = 0x100;

    private static readonly Dictionary<string, (string Version, string Region)> OldDates = new()
    {
        ["1994-09-22"] = ("1.0", "J"),
        ["1995-01-22"] = ("1.1", "J"),
    };

    /// <summary>Identifies a whole BIOS dump (512 KB from <see cref="Base"/>).</summary>
    public static BiosInfo Identify(ReadOnlySpan<byte> bios) =>
        Identify(bios.Slice(0x100, 4), bios.Slice(Size - TailLength, TailLength));

    /// <param name="dateWord">4 bytes from <see cref="DateAddress"/></param>
    /// <param name="tail">the last 100h bytes of the BIOS (from <see cref="TailAddress"/>)</param>
    public static BiosInfo Identify(ReadOnlySpan<byte> dateWord, ReadOnlySpan<byte> tail)
    {
        uint bcd = (uint)(dateWord[0] | dateWord[1] << 8 | dateWord[2] << 16 | dateWord[3] << 24);
        string date = $"{bcd >> 16:X4}-{bcd >> 8 & 0xFF:X2}-{bcd & 0xFF:X2}";
        if (!Regex.IsMatch(date, @"^(19|20)\d\d-(0[1-9]|1[0-2])-(0[1-9]|[12]\d|3[01])$"))
            throw new SharkException($"The BIOS date at BFC00100h ({bcd:X8}h) is not a date: the BIOS could not be read.");

        // the version text: printable ASCII from "System ROM Version" to the 00h
        var ascii = Encoding.ASCII.GetString(tail);
        int at = ascii.IndexOf("System ROM Version", StringComparison.Ordinal);
        if (at >= 0)
        {
            int end = ascii.IndexOf('\0', at);
            string text = ascii[at..(end < 0 ? ascii.Length : end)].Trim();
            var m = Regex.Match(text, @"Version\s+(\d+\.\d+)\s+\S+\s*([A-Z])?");
            if (m.Success) return new BiosInfo(m.Groups[1].Value, date, m.Groups[2].Value, text);
            return new BiosInfo("?", date, "", text);
        }
        return OldDates.TryGetValue(date, out var old)
            ? new BiosInfo(old.Version, date, old.Region, "")
            : new BiosInfo("unknown", date, "", "");
    }

    /// <summary>CRC-32 (IEEE, as zip) of the whole BIOS: the id FreePSXBoot puts in its image names.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ (0xEDB88320 & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }

    public static string RegionName(string region) => region switch
    {
        "A" => "America (NTSC-U)",
        "E" => "Europe (PAL)",
        "J" => "Japan (NTSC-J)",
        "T" => "Japan, DTL debug",
        _ => "",
    };
}
