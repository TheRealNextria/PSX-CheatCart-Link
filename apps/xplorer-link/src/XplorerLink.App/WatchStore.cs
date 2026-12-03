using System.Globalization;
using System.Text;

namespace XplorerLink.App;

/// <summary>One watched address: a name, the size of the value, and an optional lock.</summary>
internal sealed class WatchEntry
{
    public string Game { get; set; } = "";
    public string Name { get; set; } = "";
    public uint Address { get; set; }
    public SearchSize Size { get; set; } = SearchSize.Byte;

    /// <summary>While true the value is written again several times a second (not saved: off at start).</summary>
    public bool Locked { get; set; }
    public uint LockValue { get; set; }

    /// <summary>Last value read (null = not read yet), and the one before it.</summary>
    public uint? Current { get; set; }
    public uint? Previous { get; set; }

    public string Format(uint v) => $"{v.ToString("X" + (int)Size * 2)} ({v})";
}

/// <summary>
/// The watch list, kept in %APPDATA%\XplorerLink\watch.txt (one entry per line, tab separated:
/// game, name, address, size in bytes, last lock value). Locks are not saved.
/// </summary>
internal static class WatchStore
{
    public static List<WatchEntry> Entries { get; } = [];

    /// <summary>The list or a lock changed (entries added, removed, renamed, locked).</summary>
    public static event Action? Changed;

    /// <summary>New values were read.</summary>
    public static event Action? ValuesRead;

    public static string? LastGame { get; set; }

    public static int LockedCount => Entries.Count(e => e.Locked);

    public static IEnumerable<string> Games =>
        Entries.Select(e => e.Game).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g, StringComparer.OrdinalIgnoreCase);

    public static void Load()
    {
        Entries.Clear();
        try
        {
            if (!File.Exists(Settings.WatchFile)) return;
            foreach (var line in File.ReadAllLines(Settings.WatchFile, Encoding.UTF8))
            {
                var p = line.Split('\t');
                if (p.Length < 4 ||
                    !uint.TryParse(p[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addr) ||
                    !int.TryParse(p[3], CultureInfo.InvariantCulture, out var size) || size is not (1 or 2 or 4))
                    continue;
                uint lockValue = 0;
                if (p.Length > 4) uint.TryParse(p[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lockValue);
                Entries.Add(new WatchEntry { Game = p[0], Name = p[1], Address = addr, Size = (SearchSize)size, LockValue = lockValue });
            }
            LastGame = Entries.LastOrDefault()?.Game;
        }
        catch (IOException)
        {
            // start with an empty list
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Settings.WatchFile)!);
            var tmp = Settings.WatchFile + ".tmp";
            File.WriteAllLines(tmp, Entries.Select(e =>
                $"{Clean(e.Game)}\t{Clean(e.Name)}\t{e.Address:X8}\t{(int)e.Size}\t{e.LockValue:X}"), Encoding.UTF8);
            File.Move(tmp, Settings.WatchFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // kept in memory; saved again with the next change
        }
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    public static void Add(WatchEntry e)
    {
        Entries.Add(e);
        LastGame = e.Game;
        Save();
        Changed?.Invoke();
    }

    public static void Remove(WatchEntry e)
    {
        Entries.Remove(e);
        Save();
        Changed?.Invoke();
    }

    /// <summary>Call after editing an entry (name, address, lock).</summary>
    public static void Update()
    {
        Save();
        Changed?.Invoke();
    }

    public static void UnlockAll()
    {
        if (LockedCount == 0) return;
        foreach (var e in Entries) e.Locked = false;
        Changed?.Invoke();
    }

    public static void SetValue(WatchEntry e, uint value)
    {
        e.Previous = e.Current;
        e.Current = value;
    }

    public static void RaiseValuesRead() => ValuesRead?.Invoke();
}
