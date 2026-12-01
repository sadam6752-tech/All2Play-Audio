using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace All2PlayAudio.Audio;

/// <summary>
/// The sound of chosen programs only (e.g. Spotify, Firefox): one process loopback capture per running instance
/// (its root process with all children), mixed together. Optionally the programs are sent to a "silent" output
/// (an unused device, muted while streaming) so they are no longer heard on this computer.
/// </summary>
public sealed class AppsSource : IPcmSource
{
    private readonly object sync = new();
    private readonly Dictionary<int, (ProcessLoopback Capture, JitterBuffer Buffer)> captures = [];
    private readonly HashSet<int> starting = [];
    private readonly HashSet<int> routed = [];
    private readonly float[] mix = new float[Raop.Alac.FrameLength * 2];
    private readonly float[] part = new float[Raop.Alac.FrameLength * 2];
    private System.Threading.Timer? timer;
    private bool running;
    private bool? silentMutedBefore;
    private string? suspendedSilent;

    /// <summary>Program names without ".exe", case insensitive.</summary>
    public HashSet<string> Apps { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>MMDevice id of the output the programs are moved to, null = they stay where they are.</summary>
    public string? SilentDevice { get; private set; }

    public void Configure(IEnumerable<string> apps, string? silentDevice)
    {
        lock (sync)
        {
            var newApps = new HashSet<string>(apps, StringComparer.OrdinalIgnoreCase);
            bool deviceChanged = silentDevice != SilentDevice;
            if (running && deviceChanged)
            {
                RestoreSilentDevice();
                UnrouteAll();
            }
            if (running)
            {
                // programs taken off the list go back to the normal output and are no longer captured
                foreach (var pid in routed.ToList())
                {
                    if (!newApps.Contains(NameOf(pid)))
                    {
                        AppRouting.SetOutput(pid, null);
                        routed.Remove(pid);
                    }
                }
                foreach (var (pid, c) in captures.ToList())
                {
                    if (!newApps.Contains(NameOf(pid)))
                    {
                        c.Capture.Dispose();
                        captures.Remove(pid);
                    }
                }
            }
            Apps = newApps;
            SilentDevice = silentDevice;
            suspendedSilent = null;
            if (running && deviceChanged)
            {
                MuteSilentDevice();
            }
        }
        if (running)
        {
            Task.Run(Rescan);
        }
    }

    public void Start()
    {
        lock (sync)
        {
            if (running)
            {
                return;
            }
            running = true;
            if (SilentDevice != null && IsDefaultOutput(SilentDevice))
            {
                Log.Warn("Немой выход сейчас выход по умолчанию — приложения не перенаправляются");
                suspendedSilent = SilentDevice;
                SilentDevice = null;
            }
            MuteSilentDevice();
        }
        timer =new System.Threading.Timer(_ => Rescan(), null, 0, 3000);
    }

    public void Stop()
    {
        timer?.Dispose();
        timer = null;
        lock (sync)
        {
            running = false;
            foreach (var c in captures.Values)
            {
                c.Capture.Dispose();
            }
            captures.Clear();
            UnrouteAll();
            RestoreSilentDevice();
            if (suspendedSilent != null)
            {
                SilentDevice = suspendedSilent;
                suspendedSilent = null;
            }
        }
    }

    /// <summary>Puts programs that are still routed from an earlier run (crash) back to the normal output.</summary>
    public static void ResetRouting(IEnumerable<string> apps)
    {
        var names = new HashSet<string>(apps, StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            if (names.Contains(p.ProcessName))
            {
                AppRouting.SetOutput(p.Id, null);
            }
            p.Dispose();
        }
    }

    private void Rescan()
    {
        List<(int Pid, int Parent, string Name)> procs;
        HashSet<string> apps;
        lock (sync)
        {
            if (!running)
            {
                return;
            }
            apps = Apps;
        }
        procs = [];
        foreach (var p in Process.GetProcesses())
        {
            if (apps.Contains(p.ProcessName))
            {
                procs.Add((p.Id, ParentOf(p.Id), p.ProcessName));
            }
            p.Dispose();
        }
        var pids = procs.Select(p => p.Pid).ToHashSet();
        // a root: its parent is not the same program (Firefox and Spotify play from a child process)
        var roots = procs.Where(p => !procs.Any(q => q.Pid == p.Parent && q.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Pid).ToList();

        lock (sync)
        {
            if (!running)
            {
                return;
            }
            foreach (var (pid, c) in captures.ToList())
            {
                if (!pids.Contains(pid))
                {
                    c.Capture.Dispose();
                    captures.Remove(pid);
                    Log.Info($"Захват закончен: процесс {pid}");
                }
            }
            routed.IntersectWith(pids);
            if (SilentDevice != null)
            {
                foreach (var pid in pids.Where(p => !routed.Contains(p)))
                {
                    if (AppRouting.SetOutput(pid, SilentDevice))
                    {
                        routed.Add(pid);
                    }
                }
            }
            foreach (var pid in roots.Where(p => !captures.ContainsKey(p) && !starting.Contains(p)))
            {
                starting.Add(pid);
                _ = StartCapture(pid, procs.First(p => p.Pid == pid).Name);
            }
        }
    }

    private async Task StartCapture(int pid, string name)
    {
        try
        {
            var cap = await ProcessLoopback.StartAsync(pid).ConfigureAwait(false);
            var buffer = new JitterBuffer(44100);
            var floats = new float[44100];
            cap.DataAvailable += (data, bytes) =>
            {
                int n = bytes / 2;
                if (floats.Length < n)
                {
                    floats = new float[n];
                }
                for (int i = 0; i < n; i++)
                {
                    floats[i] = BitConverter.ToInt16(data, 2 * i) / 32768f;
                }
                buffer.Write(floats.AsSpan(0, n));
            };
            lock (sync)
            {
                starting.Remove(pid);
                if (!running || captures.ContainsKey(pid))
                {
                    cap.Dispose();
                    return;
                }
                captures[pid] = (cap, buffer);
            }
            Log.Info($"Захват приложения: {name} (процесс {pid})");
        }
        catch (Exception e)
        {
            lock (sync)
            {
                starting.Remove(pid);
            }
            Log.Warn($"Захват {name} ({pid}) не запустился: {e.Message}");
        }
    }

    public void Read(short[] pcm)
    {
        Array.Clear(mix);
        JitterBuffer[] buffers;
        lock (sync)
        {
            buffers = captures.Values.Select(c => c.Buffer).ToArray();
        }
        foreach (var b in buffers)
        {
            b.Read(part, 0, part.Length);
            for (int i = 0; i < mix.Length; i++)
            {
                mix[i] += part[i];
            }
        }
        for (int i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)Math.Clamp((int)MathF.Round(mix[i] * 32767f), short.MinValue, short.MaxValue);
        }
    }

    /// <summary>For the status line: per captured process the frames and peak since the last call.</summary>
    public string Status()
    {
        lock (sync)
        {
            if (captures.Count == 0)
            {
                return $"нет захвата (приложения: {string.Join(", ", Apps)})";
            }
            return string.Join("; ", captures.Select(c =>
            {
                var (frames, peak) = c.Value.Capture.TakeStats();
                return $"{NameOf(c.Key)}({c.Key}) кадров {frames}, пик {peak}";
            })) + $"; перенаправлено процессов: {routed.Count}";
        }
    }

    private void UnrouteAll()
    {
        foreach (var pid in routed)
        {
            AppRouting.SetOutput(pid, null);
        }
        routed.Clear();
    }

    /// <summary>The silent output is muted while streaming, in case something is connected to it.</summary>
    private void MuteSilentDevice()
    {
        if (SilentDevice == null)
        {
            return;
        }
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDevice(SilentDevice);
            silentMutedBefore = d.AudioEndpointVolume.Mute;
            d.AudioEndpointVolume.Mute = true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Немой выход: {ex.Message}");
        }
    }

    private void RestoreSilentDevice()
    {
        if (SilentDevice == null || silentMutedBefore == null)
        {
            return;
        }
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDevice(SilentDevice);
            d.AudioEndpointVolume.Mute = silentMutedBefore.Value;
        }
        catch
        {
            // device gone
        }
        silentMutedBefore = null;
    }

    private static bool IsDefaultOutput(string id)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return d.ID == id;
        }
        catch
        {
            return false;
        }
    }

    private static string NameOf(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return "";
        }
    }

    public void Dispose() => Stop();

    // parent process id
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2a;
        public IntPtr Reserved2b;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessBasicInformation info, int size, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static int ParentOf(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero)
        {
            return 0;
        }
        try
        {
            var info = new ProcessBasicInformation();
            return NtQueryInformationProcess(h, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0
                ? (int)info.InheritedFromUniqueProcessId
                : 0;
        }
        finally
        {
            CloseHandle(h);
        }
    }
}

/// <summary>Switches between "all sound" and "chosen programs" while streaming.</summary>
public sealed class SwitchableSource : IPcmSource
{
    private readonly IPcmSource all;
    private readonly AppsSource apps;
    private volatile IPcmSource current;

    public SwitchableSource(IPcmSource all, AppsSource apps)
    {
        this.all = all;
        this.apps = apps;
        current = all;
    }

    private bool running;

    public AppsSource Apps => apps;
    public bool UsesApps => current == apps;

    public void Use(bool appsOnly)
    {
        var next = appsOnly ? (IPcmSource)apps : all;
        if (next == current)
        {
            return;
        }
        var previous = current;
        current = next;
        if (running)
        {
            next.Start();
            previous.Stop();
        }
    }

    public void Start()
    {
        running = true;
        current.Start();
    }

    public void Stop()
    {
        running = false;
        current.Stop();
    }

    public void Read(short[] pcm) => current.Read(pcm);

    public string Status() => UsesApps ? apps.Status() : "весь звук";

    public void Dispose()
    {
        all.Dispose();
        apps.Dispose();
    }
}
