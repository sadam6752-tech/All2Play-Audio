namespace All2PlayAudio;

/// <summary>
/// A small log file in %APPDATA%\All2PlayAudio (the last run only): log.txt for the tray app, log-test.txt for the test
/// mode, so a test never wipes the log of the running app.
/// </summary>
public static class Log
{
    private static readonly object Sync = new();
    private static bool initialized;
    private const long MaxBytes = 5 * 1024 * 1024;
    private static int writesSinceCheck;

    public static string FilePath { get; private set; } = Path.Combine(Settings.Folder, "log.txt");
    public static bool Verbose { get; set; }

    /// <summary>Chooses the file (before the first line) and empties it.</summary>
    public static void Init(string fileName = "log.txt")
    {
        lock (Sync)
        {
            FilePath = Path.Combine(Settings.Folder, fileName);
            initialized = true;
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                File.WriteAllText(FilePath, "");
            }
            catch (Exception e)
            {
                ReportFailure($"init {FilePath}", e);
            }
        }
    }

    /// <summary>When the log itself cannot be written: the reason goes to %TEMP%\All2PlayAudio-error.txt.</summary>
    public static void ReportFailure(string what, Exception e)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "All2PlayAudio-error.txt"),
                $"{DateTime.Now:HH:mm:ss.fff} pid {Environment.ProcessId} {what}: {e.GetType().Name}: {e.Message}{Environment.NewLine}");
        }
        catch
        {
            // nothing left to do
        }
    }

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message) => Write("ERROR", message);

    public static void Debug(string message)
    {
        if (Verbose)
        {
            Write("DEBUG", message);
        }
    }

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}{Environment.NewLine}";
        System.Diagnostics.Debug.Write(line);
        if (!initialized)
        {
            Init();
        }
        lock (Sync)
        {
            try
            {
                // at most 2 × 5 MB: a full log becomes log.old.txt (replacing the older one) and a new one starts
                if (++writesSinceCheck >= 200)
                {
                    writesSinceCheck = 0;
                    var info = new FileInfo(FilePath);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        File.Move(FilePath, Path.ChangeExtension(FilePath, ".old.txt"), overwrite: true);
                    }
                }
                File.AppendAllText(FilePath, line);
            }
            catch (Exception e)
            {
                ReportFailure($"log {FilePath}", e);
            }
        }
    }
}
