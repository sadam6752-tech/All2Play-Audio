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

    private static bool SinkExists()
    {
        var (code, output) = Run("pactl", "list short sinks");
        return code == 0 && output.Split('\n').Any(l => l.Split('\t').ElementAtOrDefault(1) == SinkName);
    }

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
