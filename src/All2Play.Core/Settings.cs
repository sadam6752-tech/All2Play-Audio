using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace All2PlayAudio;

/// <summary>
/// Settings in %APPDATA%\All2PlayAudio\settings.json (Linux: ~/.config/All2PlayAudio); passwords are protected with
/// DPAPI on Windows, on Linux the file is readable by this user only.
/// </summary>
public sealed class Settings
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "All2PlayAudio");

    private static string FilePath => Path.Combine(Folder, "settings.json");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "All2PlayAudio";

    public int Volume { get; set; } = 60;
    public bool MuteLocal { get; set; }
    public bool Reconnect { get; set; } = true;
    public bool VerboseLog { get; set; }

    /// <summary>Reconnect a device that stopped playing by itself (it sent a remote command such as pause).</summary>
    public bool AutoResume { get; set; } = true;

    /// <summary>Devices that only take AirPlay 2 (instance names), so no AirPlay 1 attempt is made.</summary>
    public List<string> AirPlay2Devices { get; set; } = [];

    /// <summary>all = everything Windows plays, apps = the programs in SourceApps only.</summary>
    public string SourceMode { get; set; } = "all";

    /// <summary>Program names without .exe (Spotify, firefox).</summary>
    public List<string> SourceApps { get; set; } = [];

    /// <summary>Output (MMDevice id) the chosen programs are moved to while streaming; null = they stay.</summary>
    public string? SilentDevice { get; set; }

    /// <summary>The user (or the first automatic pick) has decided about the silent output.</summary>
    public bool SilentDeviceChosen { get; set; }

    /// <summary>auto (Windows language), ru, de, en.</summary>
    public string Language { get; set; } = "auto";
    public List<string> LastDevices { get; set; } = [];
    public Dictionary<string, string> Passwords { get; set; } = [];

    public static Settings Load()
    {
        try
        {
            // settings of an earlier name of the program are taken over once
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (var oldName in new[] { "WinCastAudio", "AirPlayWin" })
            {
                string old = Path.Combine(appData, oldName, "settings.json");
                if (!File.Exists(FilePath) && File.Exists(old))
                {
                    Directory.CreateDirectory(Folder);
                    File.Copy(old, FilePath);
                }
            }
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Настройки не прочитаны: {e.Message}");
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (!OperatingSystem.IsWindows())
            {
                // saved passwords are only obfuscated on Linux: the file is for this user only
                File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception e)
        {
            Log.ReportFailure($"settings {FilePath}", e);
            Log.Warn($"Настройки не сохранены: {e.Message}");
        }
    }

    public string? GetPassword(string device)
    {
        if (!Passwords.TryGetValue(device, out var p))
        {
            return null;
        }
        try
        {
            var bytes = Convert.FromBase64String(p);
            return Encoding.UTF8.GetString(OperatingSystem.IsWindows()
                ? ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser)
                : bytes);
        }
        catch
        {
            return null;
        }
    }

    public void SetPassword(string device, string? password)
    {
        if (password == null)
        {
            Passwords.Remove(device);
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(password);
            Passwords[device] = Convert.ToBase64String(OperatingSystem.IsWindows()
                ? ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)
                : bytes);
        }
        Save();
    }

    /// <summary>Linux: an XDG autostart entry, started by the desktop at login.</summary>
    private static string AutostartFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "autostart", "all2play-audio.desktop");

    /// <summary>Start at login (Windows: HKCU Run, Linux: ~/.config/autostart).</summary>
    public static bool Autostart
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                return File.Exists(AutostartFile);
            }
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
        set
        {
            if (!OperatingSystem.IsWindows())
            {
                if (value)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
                    File.WriteAllText(AutostartFile,
                        "[Desktop Entry]\nType=Application\nName=All2Play Audio\nComment=AirPlay for this computer\n" +
                        $"Exec=\"{Environment.ProcessPath}\"\nIcon=all2play-audio\nTerminal=false\nX-GNOME-Autostart-enabled=true\n");
                }
                else
                {
                    File.Delete(AutostartFile);
                }
                return;
            }
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.DeleteValue("AirPlayWin", false); // entries of earlier names
            key.DeleteValue("WinCastAudio", false);
            if (value)
            {
                key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
            }
            else
            {
                key.DeleteValue(RunName, false);
            }
        }
    }
}
