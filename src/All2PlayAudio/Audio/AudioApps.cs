using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace All2PlayAudio.Audio;

/// <summary>What the sound menu lists: programs with an audio session, and the output devices.</summary>
public static class AudioApps
{
    /// <summary>Programs that have an audio session on any output (name without .exe, and a readable title).</summary>
    public static List<(string Name, string Title)> Playing()
    {
        var result = new List<(string Name, string Title)>();
        int own = Environment.ProcessId;
        try
        {
            using var e = new MMDeviceEnumerator();
            foreach (var dev in e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        int pid = (int)sessions[i].GetProcessID;
                        if (pid == 0 || pid == own)
                        {
                            continue; // system sounds, ourselves
                        }
                        try
                        {
                            using var p = Process.GetProcessById(pid);
                            string name = p.ProcessName;
                            if (result.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                            {
                                continue;
                            }
                            string title = name;
                            try
                            {
                                var description = p.MainModule?.FileVersionInfo.FileDescription;
                                if (!string.IsNullOrWhiteSpace(description))
                                {
                                    title = description.Trim();
                                }
                            }
                            catch
                            {
                                // protected process
                            }
                            result.Add((name, title));
                        }
                        catch
                        {
                            // process ended
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Список приложений: {ex.Message}");
        }
        return result;
    }

    /// <summary>Active outputs, the current default marked.</summary>
    public static List<(string Id, string Name, bool IsDefault)> Outputs()
    {
        var result = new List<(string Id, string Name, bool IsDefault)>();
        try
        {
            using var e = new MMDeviceEnumerator();
            string? def = null;
            try
            {
                using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                def = d.ID;
            }
            catch
            {
                // no default device
            }
            foreach (var dev in e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    result.Add((dev.ID, dev.FriendlyName, dev.ID == def));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Список выходов: {ex.Message}");
        }
        return result;
    }
}
