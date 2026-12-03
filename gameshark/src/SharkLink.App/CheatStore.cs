namespace SharkLink.App;

/// <summary>
/// The working code list of the app. It is saved to %APPDATA%\SharkLink\cheats.txt (GSPro text format)
/// after every change, so it is still there after closing the editor or the app.
/// </summary>
/// <remarks>
/// Next to the text file the last download (codes_last.bin) and the ROM the list was opened from
/// (rom_source.bin) are kept. When the text file still holds the same list, the list is taken from
/// those, so its names keep their original bytes and an unchanged list uploads byte for byte the same.
/// </remarks>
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
                    if (File.Exists(Settings.CheatFile))
                    {
                        _list = CheatList.LoadText(Settings.CheatFile);
                        if (Original() is { } original && original.SameContent(_list)) _list = original;
                    }
                }
                catch
                {
                    _list = null;
                }
            }
            return _list;
        }
    }

    /// <summary>The list as last downloaded or opened from a ROM, with its original name bytes.</summary>
    private static CheatList? Original()
    {
        try
        {
            if (SourceRom is { } rom && GameSharkRom.Find(rom) is { } found) return found.List;
            if (File.Exists(Settings.CodesFile)) return CheatList.FromCodeBlob(File.ReadAllBytes(Settings.CodesFile));
        }
        catch (SharkException)
        {
        }
        return null;
    }

    /// <summary>True when the list has edits that are not on the cartridge.</summary>
    public static bool Edited => File.Exists(Settings.CheatEditedFile);

    /// <summary>The ROM file the list was opened from (Save ROM builds a new image from it), or null.</summary>
    public static byte[]? SourceRom
    {
        get
        {
            try { return File.Exists(Settings.SourceRomFile) ? File.ReadAllBytes(Settings.SourceRomFile) : null; }
            catch { return null; }
        }
    }

    /// <summary>The list read from the cartridge replaces the working list.</summary>
    public static void SetDownloaded(CheatList list, byte[] blob)
    {
        _list = list;
        _loaded = true;
        Directory.CreateDirectory(Settings.Dir);
        try { File.WriteAllBytes(Settings.CodesFile, blob); } catch { /* the list matters more */ }
        TryDelete(Settings.SourceRomFile);
        Save();
        TryDelete(Settings.CheatEditedFile);
        Replaced?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>A list opened from a file (text, code list or ROM) replaces the working list.</summary>
    /// <param name="rom">the ROM image the list came from, or null</param>
    public static void SetOpened(CheatList list, byte[]? rom = null)
    {
        _list = list;
        _loaded = true;
        Directory.CreateDirectory(Settings.Dir);
        if (rom is not null)
        {
            try { File.WriteAllBytes(Settings.SourceRomFile, rom); } catch { }
        }
        else
        {
            TryDelete(Settings.SourceRomFile);
        }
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

    public static byte[]? LastDownload => File.Exists(Settings.CodesFile) ? File.ReadAllBytes(Settings.CodesFile) : null;

    private static void Save()
    {
        if (_list is null) return;
        Directory.CreateDirectory(Settings.Dir);
        _list.SaveText(Settings.CheatFile);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
