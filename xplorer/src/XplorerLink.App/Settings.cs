namespace XplorerLink.App;

/// <summary>Tiny settings store: %APPDATA%\XplorerLink\lastport.txt</summary>
internal static class Settings
{
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XplorerLink");

    private static string PortFile => Path.Combine(Dir, "lastport.txt");

    /// <summary>The working cheat list, kept between sessions (X-Link text format).</summary>
    public static string CheatFile => Path.Combine(Dir, "cheats.txt");

    /// <summary>Exists while the working cheat list has edits that are not on the cartridge.</summary>
    public static string CheatEditedFile => Path.Combine(Dir, "cheats.edited");

    /// <summary>The last cheat ROM downloaded from the cartridge.</summary>
    public static string RomFile => Path.Combine(Dir, "rom_last.bin");

    /// <summary>The trainer search state, saved after every step.</summary>
    public static string SearchFile => Path.Combine(Dir, "search.bin");

    /// <summary>The watch list (named addresses).</summary>
    public static string WatchFile => Path.Combine(Dir, "watch.txt");

    /// <summary>ROM backups made before every upload.</summary>
    public static string BackupDir => Path.Combine(Dir, "backups");

    /// <summary>The log: status lines, errors and upload steps (see <see cref="AppLog"/>).</summary>
    public static string LogFile => Path.Combine(Dir, "xplorerlink.log");

    public static string? LastPort
    {
        get
        {
            try { return File.Exists(PortFile) ? File.ReadAllText(PortFile).Trim() : null; }
            catch { return null; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(PortFile, value ?? "");
            }
            catch
            {
                // not important
            }
        }
    }
}
