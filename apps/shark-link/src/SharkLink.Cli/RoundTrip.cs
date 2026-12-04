using SharkLink;

/// <summary>
/// Offline test: reads the code list of every ROM dump (or every code list downloaded from a cartridge)
/// and rebuilds it. A file passes when
/// 1. the list is found and rebuilt byte for byte (the list area and the whole ROM image), and
/// 2. the list survives the GSPro text format and the cartridge transfer format with the same content.
/// Also reported: how many names come out of the text file with other token bytes than in the ROM
/// (the content is the same; only an upload of that text file would differ in those bytes).
/// </summary>
internal static class RoundTrip
{
    public static int Run(IEnumerable<string> inputs)
    {
        var files = new List<string>();
        foreach (var i in inputs)
        {
            if (Directory.Exists(i)) files.AddRange(Directory.GetFiles(i).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            else files.Add(i);
        }
        int failed = 0;
        foreach (var f in files)
        {
            string name = Path.GetFileName(f);
            try
            {
                var problems = new List<string>();
                var note = Check(File.ReadAllBytes(f), problems);
                if (problems.Count == 0) Console.WriteLine($"OK    {name}: {note}");
                else
                {
                    failed++;
                    Console.WriteLine($"FAIL  {name}: {note}");
                    foreach (var p in problems) Console.WriteLine($"        {p}");
                }
            }
            catch (Exception e) when (e is SharkException or IOException or FormatException)
            {
                failed++;
                Console.WriteLine($"FAIL  {name}: {e.Message}");
            }
        }
        Console.WriteLine();
        Console.WriteLine(failed == 0 ? $"All {files.Count} files passed." : $"{failed} of {files.Count} files FAILED.");
        return failed == 0 ? 0 : 1;
    }

    private static string Check(byte[] data, List<string> problems)
    {
        CheatList list;
        string what;
        byte[] original;
        if (GameSharkRom.Find(data) is { } found)
        {
            list = found.List;
            var l = found.Layout;
            what = $"{l.Format} list at {l.Offset:X5}h ({l.Releases}; ROM says {GameSharkRom.VersionText(data)}), " +
                   $"{found.Length:N0} of {l.Capacity:N0} bytes";
            original = data[l.Offset..found.ListEnd];

            var bytes = list.ToBytes(l.Format, list.Terminator);
            if (!bytes.AsSpan().SequenceEqual(original))
                problems.Add($"rebuilt list differs ({Diff(original, bytes)})");
            var image = GameSharkRom.BuildImage(data, found, list);
            if (!image.AsSpan().SequenceEqual(data))
                problems.Add($"rebuilt ROM image differs ({Diff(data, image)})");
        }
        else
        {
            list = CheatList.FromCodeBlob(data);
            what = $"code list from a cartridge, {data.Length:N0} bytes";
            original = data;
            var blob = list.ToCodeBlob();
            if (!blob.AsSpan().SequenceEqual(data))
                problems.Add($"rebuilt code list differs ({Diff(data, blob)})");
        }

        // GSPro text file: same content, and the same bytes when the names encode the same
        var text = CheatList.ParseText(CheatList.FromFileBytes(CheatList.ToFileBytes(list.ToText())));
        text.Format = list.Format;
        text.Terminator = list.Terminator;
        if (!text.SameContent(list)) problems.Add("the text file does not give the same list back");
        int names = 0, other = 0;
        foreach (var g in list.Games)
        {
            names++;
            if (!Reencodes(g.Name, g.RomName, list.Format)) { other++; Verbose(g.Name, g.RomName); }
            foreach (var c in g.Cheats)
            {
                if (c.IsMaster) continue;
                names++;
                if (!Reencodes(c.Name, c.RomName, list.Format)) { other++; Verbose(c.Name, c.RomName); }
            }
        }

        // the transfer format of the cartridge (V2)
        // (a 1.99 list has names over NameCodec.MaxLength, which a Pro 3.x cannot take: skip it there)
        bool longNames = list.Format == ListFormat.V1 && list.Games.Any(g =>
            !NameCodec.FitsLength(g.Name, ListFormat.V2, out _) || g.Cheats.Any(c => !NameCodec.FitsLength(c.Name, ListFormat.V2, out _)));
        if (!longNames)
        {
            var again = CheatList.FromCodeBlob(list.ToCodeBlob());
            if (!SameExceptMaster(again, list)) problems.Add("the cartridge transfer format does not give the same list back");
        }

        return $"{what}; {list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes; " +
               (other == 0 ? "all names re-encode exactly" : $"{other} of {names} names re-encode with other token bytes");
    }

    /// <summary>Set SHARKLINK_VERBOSE=1 to list the names that re-encode with other token bytes.</summary>
    private static void Verbose(string name, RawName? raw)
    {
        if (Environment.GetEnvironmentVariable("SHARKLINK_VERBOSE") == "1")
            Console.WriteLine($"        \"{name}\" was {Convert.ToHexString(raw!.Bytes)}");
    }

    private static bool Reencodes(string name, RawName? raw, ListFormat f) =>
        raw is null || NameCodec.Encode(f == ListFormat.V1 ? name.ToUpperInvariant() : name, f).AsSpan().SequenceEqual(raw.Bytes);

    /// <summary>A 1.99 list's master codes become a normal cheat in format V2.</summary>
    private static bool SameExceptMaster(CheatList v2, CheatList list)
    {
        var copy = list.Clone();
        foreach (var c in copy.Games.SelectMany(g => g.Cheats)) c.IsMaster = false;
        return v2.SameContent(copy);
    }

    private static string Diff(byte[] a, byte[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
            if (a[i] != b[i]) return $"first at byte {i:X}h: {a[i]:X2} vs {b[i]:X2}; lengths {a.Length:N0} / {b.Length:N0}";
        return $"lengths {a.Length:N0} / {b.Length:N0}";
    }
}
