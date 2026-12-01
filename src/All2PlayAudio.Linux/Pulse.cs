using System.Diagnostics;

namespace All2PlayAudio.Linux;

/// <summary>
/// The sound server through its command line tools (pactl, parec from pulseaudio-utils). They speak to PulseAudio and to
/// PipeWire (pipewire-pulse) alike, which is what Linux Mint and Ubuntu run.
/// </summary>
public static class Pulse
{
    /// <summary>The virtual output "All2Play": programs sent there are heard on the AirPlay speakers only.</summary>
    public const string SinkName = "all2play";
    public const string SinkMonitor = SinkName + ".monitor";

    public static (int Code, string Output) Run(string file, string arguments, int timeoutMs = 5000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.Environment["LC_ALL"] = "C"; // untranslated output
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                p.Kill(true);
                return (-1, "timeout");
            }
            Task.WaitAll(output, error);
            return (p.ExitCode, (output.Result + error.Result).Trim());
        }
        catch (Exception e)
        {
            return (-1, e.Message); // tool missing
        }
    }

    /// <summary>pactl and parec are there and the sound server answers.</summary>
    public static bool Available(out string problem)
    {
        var (code, output) = Run("pactl", "info");
        if (code != 0)
        {
            problem = output;
            return false;
        }
        (code, output) = Run("parec", "--version");
        problem = code == 0 ? "" : output;
        return code == 0;
    }

    public static string? DefaultSink()
    {
        var (code, output) = Run("pactl", "get-default-sink");
        if (code == 0 && output.Length > 0 && !output.Contains(' '))
        {
            return output;
        }
        // older pactl: from "pactl info"
        (code, output) = Run("pactl", "info");
        return output.Split('\n').FirstOrDefault(l => l.StartsWith("Default Sink:"))?["Default Sink:".Length..].Trim();
    }

    public static void SetDefaultSink(string name) => Run("pactl", $"set-default-sink {name}");

    /// <summary>Moves every playing stream to the sink.</summary>
    public static void MoveAllStreams(string sink)
    {
        var (code, output) = Run("pactl", "list short sink-inputs");
        if (code != 0)
        {
            return;
        }
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var id = line.Split('\t')[0].Trim();
            if (int.TryParse(id, out _))
            {
                Run("pactl", $"move-sink-input {id} {sink}");
            }
        }
    }

    private static bool SinkExists() => SinkIndex(SinkName) != null;

    /// <summary>Index of a sink by name (sink inputs name their sink by index).</summary>
    public static int? SinkIndex(string name)
    {
        var (code, output) = Run("pactl", "list short sinks");
        if (code != 0)
        {
            return null;
        }
        foreach (var line in output.Split('\n'))
        {
            var cols = line.Split('\t');
            if (cols.Length > 1 && cols[1] == name && int.TryParse(cols[0], out int index))
            {
                return index;
            }
        }
        return null;
    }

    /// <summary>A playing stream: its id, the sink it plays on, the program (title and executable name).</summary>
    public readonly record struct Stream(int Id, int Sink, string Title, string Binary);

    /// <summary>All playing streams with their program ("pactl list sink-inputs").</summary>
    public static List<Stream> Streams()
    {
        var list = new List<Stream>();
        var (code, output) = Run("pactl", "list sink-inputs");
        if (code != 0)
        {
            return list;
        }
        int id = -1, sink = -1, pid = 0;
        string title = "", binary = "";
        void Flush()
        {
            if (id < 0)
            {
                return;
            }
            // the process that really plays: Telegram plays through an embedded VLC and reports itself as "vlc"
            string? exe = ExeName(pid);
            string key = exe ?? (binary.Length > 0 ? binary : title);
            if (key.Length == 0)
            {
                return;
            }
            string shown = title.Length == 0 ? key
                : exe != null && !exe.Equals(binary, StringComparison.OrdinalIgnoreCase) ? $"{Capitalize(exe)} — {title}"
                : title;
            list.Add(new Stream(id, sink, shown, key));
        }
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Sink Input #"))
            {
                Flush();
                id = int.TryParse(line["Sink Input #".Length..], out int n) ? n : -1;
                sink = -1;
                pid = 0;
                title = binary = "";
            }
            else if (line.StartsWith("Sink:"))
            {
                sink = int.TryParse(line["Sink:".Length..].Trim(), out int s) ? s : -1;
            }
            else if (line.StartsWith("application.name = "))
            {
                title = Unquote(line["application.name = ".Length..]);
            }
            else if (line.StartsWith("application.process.binary = "))
            {
                binary = Unquote(line["application.process.binary = ".Length..]);
            }
            else if (line.StartsWith("application.process.id = ") && pid == 0)
            {
                int.TryParse(Unquote(line["application.process.id = ".Length..]), out pid);
            }
            else if (line.StartsWith("pipewire.sec.pid = "))
            {
                // PipeWire's own view of the process (right also for Flatpak apps, whose own id is of their sandbox)
                if (int.TryParse(Unquote(line["pipewire.sec.pid = ".Length..]), out int secPid) && secPid > 0)
                {
                    pid = secPid;
                }
            }
        }
        Flush();
        return list;
    }

    private static string Unquote(string s) => s.Trim().Trim('"');

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>File name of the program of a process (/proc/PID/exe), e.g. "Telegram"; null when not readable.</summary>
    private static string? ExeName(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }
        try
        {
            var target = new FileInfo($"/proc/{pid}/exe").LinkTarget;
            if (string.IsNullOrEmpty(target))
            {
                return null;
            }
            target = target.Replace(" (deleted)", "");
            var name = Path.GetFileName(target);
            return name.Length > 0 ? name : null;
        }
        catch
        {
            return null; // another user's process, or not Linux
        }
    }

    /// <summary>
    /// "pactl subscribe": calls back at once when a playing stream appears, so a new stream of a selected program is
    /// moved before much of it was heard on the computer. Restarts itself if the sound server restarts.
    /// </summary>
    public static void Subscribe(Action onNewStream, CancellationToken stop)
    {
        new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var psi = new ProcessStartInfo("pactl", "subscribe")
                    {
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    psi.Environment["LC_ALL"] = "C";
                    using var p = Process.Start(psi)!;
                    using var reg = stop.Register(() =>
                    {
                        try
                        {
                            p.Kill();
                        }
                        catch
                        {
                            // gone
                        }
                    });
                    string? line;
                    while ((line = p.StandardOutput.ReadLine()) != null)
                    {
                        if (line.Contains("'new' on sink-input"))
                        {
                            onNewStream();
                        }
                    }
                }
                catch
                {
                    // pactl missing: the 3 s timer still does the work
                    return;
                }
                if (!stop.IsCancellationRequested)
                {
                    Thread.Sleep(2000);
                }
            }
        }) { IsBackground = true, Name = "pactl subscribe" }.Start();
    }

    public static void MoveStream(int id, string sink) => Run("pactl", $"move-sink-input {id} {sink}");

    /// <summary>Creates the virtual output "All2Play" (a null sink) if it is not there yet.</summary>
    public static void EnsureSink()
    {
        if (SinkExists())
        {
            return;
        }
        var (code, output) = Run("pactl",
            $"load-module module-null-sink sink_name={SinkName} sink_properties=device.description=All2Play");
        if (code == 0)
        {
            Log.Info($"Выход «All2Play» создан (модуль {output})");
        }
        else
        {
            Log.Warn($"Выход «All2Play» не создан: {output}");
        }
    }

    /// <summary>Removes the virtual output again (also one left over from a crash).</summary>
    public static void RemoveSink()
    {
        var (code, output) = Run("pactl", "list short modules");
        if (code != 0)
        {
            return;
        }
        foreach (var line in output.Split('\n'))
        {
            var cols = line.Split('\t');
            if (cols.Length > 2 && cols[1] == "module-null-sink" && cols[2].Contains($"sink_name={SinkName}"))
            {
                Run("pactl", $"unload-module {cols[0]}");
            }
        }
    }
}
