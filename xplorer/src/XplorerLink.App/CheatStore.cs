namespace XplorerLink.App;

/// <summary>
/// The working cheat list of the app. It is saved to %APPDATA%\XplorerLink\cheats.txt
/// after every change, so it is still there after closing the editor or the app.
/// </summary>
internal static class CheatStore
{
    private static CheatList? _list;
    private static bool _loaded;

    /// <summary>Raised after every change (edit, download, open).</summary>
    public static event Action? Changed;

    /// <summary>Raised when a whole new list replaces the working list (download, open).</summary>
    public static event Action? Replaced;

    /// <summary>The working list, or null when nothing was downloaded or opened yet.</summary>
    public static CheatList? List
    {
        get
        {
            if (!_loaded)
            {
                _loaded = true;
                try
                {
                    if (File.Exists(Settings.CheatFile)) _list = CheatList.LoadXlinkText(Settings.CheatFile);
                }
                catch
                {
                    _list = null;
                }
            }
            return _list;
        }
    }

    /// <summary>True when the list has edits that are not on the cartridge.</summary>
    public static bool Edited => File.Exists(Settings.CheatEditedFile);

    /// <summary>The list read from the cartridge replaces the working list.</summary>
    public static void SetDownloaded(CheatList list, byte[] rom)
    {
        _list = list;
        _loaded = true;
        Save();
        TryDelete(Settings.CheatEditedFile);
        try { File.WriteAllBytes(Settings.RomFile, rom); } catch { /* the list matters more */ }
        Replaced?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>A list opened from a file replaces the working list.</summary>
    public static void SetOpened(CheatList list)
    {
        _list = list;
        _loaded = true;
        Replaced?.Invoke();
        MarkEdited();
    }

    /// <summary>Call after every edit.</summary>
    public static void MarkEdited()
    {
        Save();
        try { File.WriteAllText(Settings.CheatEditedFile, DateTime.Now.ToString("s")); } catch { }
        Changed?.Invoke();
    }

    public static byte[]? LastRom => File.Exists(Settings.RomFile) ? File.ReadAllBytes(Settings.RomFile) : null;

    private static void Save() => _list?.SaveXlinkText(Settings.CheatFile);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
