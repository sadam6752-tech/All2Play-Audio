using All2PlayAudio.Audio;
using All2PlayAudio.Discovery;
using All2PlayAudio.Raop;

namespace All2PlayAudio;

/// <summary>
/// Without UI, for tests and diagnosis (result in the log, exit code 0 = ok):
/// <c>--list [seconds]</c> logs the devices found;
/// <c>--test "name" [seconds] [sine|loopback] [password]</c> finds the device by name and streams to it.
/// </summary>
public static class TestMode
{
    public static int Run(string[] args)
    {
        Log.Verbose = true;
        try
        {
            return args[0] switch
            {
                "--list" => List(args.Length > 1 ? double.Parse(args[1]) : 5),
                "--test" => Stream(args[1], args.Length > 2 ? double.Parse(args[2]) : 5,
                    args.Length > 3 ? args[3] : "sine", args.Length > 4 && args[4] != "-" ? args[4] : null,
                    args.Length > 5 && args[5] == "mute", args.Length > 6 ? int.Parse(args[6]) : 50),
                "--test-apps" => CaptureApps(args[1].Split(','), args.Length > 2 ? double.Parse(args[2]) : 8,
                    args.Length > 3 ? args[3] : "S/PDIF"),
                "--test-proc" => CaptureProcess(int.Parse(args[1]), args.Length > 2 ? double.Parse(args[2]) : 6,
                    args.Length > 3 ? double.Parse(args[3]) : 2),
                _ => 2,
            };
        }
        catch (Exception e)
        {
            Log.Error($"Test: {e}");
            return 1;
        }
    }

    /// <summary>
    /// The "chosen programs" source as the app uses it: routes the programs to the silent output, captures and mixes
    /// them, logs the level and on which output each program's sessions are; at the end everything goes back.
    /// </summary>
    private static int CaptureApps(string[] apps, double seconds, string silentMatch)
    {
        var silent = AudioApps.Outputs().FirstOrDefault(o => o.Name.Contains(silentMatch, StringComparison.OrdinalIgnoreCase));
        Log.Info($"Test: приложения {string.Join(", ", apps)}, немой выход {silent.Name ?? "-"}");
        using var src = new AppsSource();
        src.Configure(apps, silent.Id);
        src.Start();
        var pcm = new short[Raop.Alac.FrameLength * 2];
        var start = DateTime.Now;
        double next = 0.5;
        int peak = 0;
        long n = 0;
        while ((DateTime.Now - start).TotalSeconds < seconds)
        {
            // read at the pace of the stream
            double due = n * Raop.Alac.FrameLength / (double)Raop.Alac.SampleRate;
            if ((DateTime.Now - start).TotalSeconds < due)
            {
                Thread.Sleep(1);
                continue;
            }
            src.Read(pcm);
            n++;
            foreach (var s in pcm)
            {
                peak = Math.Max(peak, Math.Abs((int)s));
            }
            if (due >= next)
            {
                Log.Info($"LEVEL t={due:0.0} peak={peak} outputs: {SessionsOf(apps)}");
                peak = 0;
                next += 1;
            }
        }
        src.Stop();
        Thread.Sleep(1000);
        Log.Info($"Test: после остановки — {SessionsOf(apps)}");
        Log.Info("RESULT ok");
        return 0;
    }

    private static string SessionsOf(string[] apps)
    {
        var found = new List<string>();
        using var e = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        foreach (var dev in e.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
        {
            var sessions = dev.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive)
                {
                    continue;
                }
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById((int)s.GetProcessID);
                    if (apps.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    {
                        found.Add($"{p.ProcessName}→{dev.FriendlyName}");
                    }
                }
                catch
                {
                    // ended
                }
            }
        }
        return found.Count == 0 ? "-" : string.Join("; ", found.Distinct());
    }

    /// <summary>
    /// Captures one process and logs the peak level every 0.5 s; after <paramref name="muteAfter"/> seconds the
    /// process is muted in the volume mixer (and unmuted at the end): does the capture still get its sound?
    /// </summary>
    private static int CaptureProcess(int pid, double seconds, double muteAfter)
    {
        int peak = 0;
        var sync = new object();
        using var cap = ProcessLoopback.StartAsync(pid).GetAwaiter().GetResult();
        cap.DataAvailable += (data, bytes) =>
        {
            int p = 0;
            for (int i = 0; i + 1 < bytes; i += 2)
            {
                p = Math.Max(p, Math.Abs((int)BitConverter.ToInt16(data, i)));
            }
            lock (sync)
            {
                peak = Math.Max(peak, p);
            }
        };
        Log.Info($"Test: захват процесса {pid} запущен");
        var muted = new List<NAudio.CoreAudioApi.AudioSessionControl>();
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < seconds)
        {
            Thread.Sleep(500);
            double t = (DateTime.Now - start).TotalSeconds;
            if (muted.Count == 0 && t >= muteAfter)
            {
                foreach (var dev in enumerator.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        if ((int)s.GetProcessID == pid)
                        {
                            s.SimpleAudioVolume.Mute = true;
                            muted.Add(s);
                        }
                    }
                }
                Log.Info($"Test: {t:0.0} s — звук процесса выключен в микшере ({muted.Count} сесс.)");
            }
            int p;
            lock (sync)
            {
                p = peak;
                peak = 0;
            }
            Log.Info($"LEVEL t={t:0.0} peak={p}{(muted.Count > 0 ? " (muted)" : "")}");
        }
        foreach (var s in muted)
        {
            s.SimpleAudioVolume.Mute = false;
        }
        Log.Info("RESULT ok");
        return 0;
    }

    private static int List(double seconds)
    {
        using var browser = new MdnsBrowser();
        browser.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        foreach (var d in browser.Devices)
        {
            Log.Info($"DEVICE {d}");
        }
        Log.Info($"RESULT {browser.Devices.Count} device(s)");
        return 0;
    }

    private static int Stream(string name, double seconds, string kind, string? password, bool mute, int volume)
    {
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        using var output = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
        bool mutedBefore = output.AudioEndpointVolume.Mute;
        if (mute)
        {
            output.AudioEndpointVolume.Mute = true;
            Log.Info($"Test: «{output.FriendlyName}» stumm");
        }
        try
        {
            return StreamTo(name, seconds, kind, password, volume);
        }
        finally
        {
            output.AudioEndpointVolume.Mute = mutedBefore;
        }
    }

    private static int StreamTo(string name, double seconds, string kind, string? password, int volume)
    {
        using var browser = new MdnsBrowser();
        AirPlayDevice? device = null;
        if (System.Net.IPEndPoint.TryParse(name, out var ep) && ep.Port > 0)
        {
            // direct address, encrypted like an RSA capable receiver
            device = new AirPlayDevice { Instance = name, Address = ep.Address, Port = ep.Port };
            device.Txt["et"] = "0,1";
        }
        else
        {
            browser.Start();
        }
        for (int i = 0; i < 100 && device == null; i++)
        {
            Thread.Sleep(100);
            device = browser.Devices.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        if (device == null)
        {
            Log.Error($"RESULT device «{name}» not found");
            return 3;
        }
        IPcmSource source = kind == "loopback" ? new LoopbackSource() : new SineSource();
        using var streamer = new Streamer(source);
        streamer.EnsureRunning();
        var session = new RaopSession(device);
        session.Connect(streamer.NextRtp, volume, password);
        streamer.Add(session);
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        streamer.Remove(session);
        session.Stop();
        Log.Info("RESULT ok");
        return 0;
    }
}

