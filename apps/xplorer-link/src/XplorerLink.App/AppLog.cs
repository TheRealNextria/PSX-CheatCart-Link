namespace XplorerLink.App;

/// <summary>
/// A plain text log in %APPDATA%\XplorerLink\xplorerlink.log: every status line, error and upload step,
/// with a time stamp. Above 1 MB the file is moved to xplorerlink.old.log and a new one is started.
/// Logging never throws.
/// </summary>
internal static class AppLog
{
    private const long MaxSize = 1024 * 1024;
    private static readonly object Gate = new();

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var file = Settings.LogFile;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var info = new FileInfo(file);
                if (info.Exists && info.Length > MaxSize)
                    File.Move(file, Path.ChangeExtension(file, ".old.log"), overwrite: true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text.ReplaceLineEndings(" | ")}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a log must never stop the app
        }
    }
}
