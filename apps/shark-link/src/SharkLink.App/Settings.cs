namespace SharkLink.App;

/// <summary>Tiny settings store in %APPDATA%\SharkLink.</summary>
internal static class Settings
{
    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SharkLink");

    private static string PortFile => Path.Combine(Dir, "lastport.txt");

    /// <summary>The working code list, kept between sessions (GSPro text format).</summary>
    public static string CheatFile => Path.Combine(Dir, "cheats.txt");

    /// <summary>Exists while the working list has edits that are not on the cartridge.</summary>
    public static string CheatEditedFile => Path.Combine(Dir, "cheats.edited");

    /// <summary>The last code list downloaded from the cartridge, exactly as it came (command 7Dh).</summary>
    public static string CodesFile => Path.Combine(Dir, "codes_last.bin");

    /// <summary>The ROM file the working list was opened from (for Save ROM).</summary>
    public static string SourceRomFile => Path.Combine(Dir, "rom_source.bin");

    /// <summary>The trainer search state, saved after every step.</summary>
    public static string SearchFile => Path.Combine(Dir, "search.bin");

    /// <summary>Backups of the cartridge's code list, made before every upload.</summary>
    public static string BackupDir => Path.Combine(Dir, "backups");

    private static string BiosFile => Path.Combine(Dir, "bios.txt");

    /// <summary>The PS1 BIOS as last read in a game (shown in Cart Info, also in the menu).</summary>
    public static string? LastBios
    {
        get
        {
            try { return File.Exists(BiosFile) ? File.ReadAllText(BiosFile).Trim() : null; }
            catch { return null; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(BiosFile, value ?? "");
            }
            catch
            {
                // not important
            }
        }
    }

    private static string CartTypeFile => Path.Combine(Dir, "carttype.txt");

    /// <summary>The cartridge type chosen next to Connect ("Pro 3.x" or "2.0 – 2.4").</summary>
    public static string? CartType
    {
        get
        {
            try { return File.Exists(CartTypeFile) ? File.ReadAllText(CartTypeFile).Trim() : null; }
            catch { return null; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(CartTypeFile, value ?? "");
            }
            catch
            {
                // not important
            }
        }
    }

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
