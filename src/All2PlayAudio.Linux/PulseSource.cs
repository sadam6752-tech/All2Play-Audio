using System.Diagnostics;
using All2PlayAudio.Audio;

namespace All2PlayAudio.Linux;

/// <summary>
/// Sound from the sound server: "parec" records the monitor of an output (all sound: the monitor of the default output,
/// selected programs: the monitor of the virtual output "All2Play") as 44.1 kHz stereo 16 bit. When the output to
/// record changes (another default output, another mode), parec is started again.
/// </summary>
public sealed class PulseSource : IPcmSource
{
    private readonly Func<string> wantedDevice;
    private readonly JitterBuffer buffer = new(44100);
    private readonly float[] mix = new float[Raop.Alac.FrameLength * 2];
    private readonly object sync = new();
    private Process? parec;
    private string? current;
    private System.Threading.Timer? watch;
    private volatile bool running;
    private long frames;
    private int peak;

    /// <param name="wantedDevice">Source to record: "@DEFAULT_MONITOR@" or "all2play.monitor"</param>
    public PulseSource(Func<string> wantedDevice) => this.wantedDevice = wantedDevice;

    public void Start()
    {
        lock (sync)
        {
            if (running)
            {
                return;
            }
            running = true;
            Launch();
        }
        watch = new System.Threading.Timer(_ => Check(), null, 2000, 2000);
    }

    public void Stop()
    {
        watch?.Dispose();
        watch = null;
        lock (sync)
        {
            running = false;
            Kill();
            current = null;
        }
        buffer.Clear();
    }

    /// <summary>"@DEFAULT_MONITOR@" as the real name, so a change of the default output is noticed.</summary>
    private string Resolve()
    {
        var want = wantedDevice();
        return want == "@DEFAULT_MONITOR@" && Pulse.DefaultSink() is { Length: > 0 } sink ? sink + ".monitor" : want;
    }

    private void Check()
    {
        string want = Resolve();
        lock (sync)
        {
            if (running && want != current)
            {
                Log.Info($"Захват: {current} → {want}");
                Kill();
                Launch(want);
            }
        }
    }

    private void Launch(string? device = null)
    {
        device ??= Resolve();
        current = device;
        try
        {
            var psi = new ProcessStartInfo("parec",
                $"-d {device} --format=s16le --rate=44100 --channels=2 --raw --latency-msec=20 --client-name=\"All2Play Audio\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            var p = Process.Start(psi)!;
            parec = p;
            _ = p.StandardError.ReadToEndAsync().ContinueWith(t =>
            {
                if (t.Result.Trim().Length > 0)
                {
                    Log.Warn($"parec: {t.Result.Trim()}");
                }
            });
            new Thread(() => ReadLoop(p, device)) { IsBackground = true, Name = "parec" }.Start();
            Log.Info($"Захват: {device}");
        }
        catch (Exception e)
        {
            Log.Error($"parec не запустился ({e.Message}) — установите pulseaudio-utils");
        }
    }

    private void Kill()
    {
        try
        {
            parec?.Kill();
        }
        catch
        {
            // already gone
        }
        parec?.Dispose();
        parec = null;
    }

    private void ReadLoop(Process p, string device)
    {
        var bytes = new byte[8192];
        var floats = new float[bytes.Length / 2];
        int carry = 0; // bytes of an incomplete frame at the start of "bytes"
        try
        {
            var stream = p.StandardOutput.BaseStream;
            while (true)
            {
                int n = stream.Read(bytes, carry, bytes.Length - carry);
                if (n <= 0)
                {
                    break;
                }
                int total = carry + n;
                int usable = total & ~3; // whole frames: 2 channels × 16 bit
                int samples = usable / 2;
                int localPeak = 0;
                for (int i = 0; i < samples; i++)
                {
                    short v = (short)(bytes[2 * i] | (bytes[2 * i + 1] << 8));
                    floats[i] = v / 32768f;
                    localPeak = Math.Max(localPeak, Math.Abs((int)v));
                }
                buffer.Write(floats.AsSpan(0, samples));
                Interlocked.Add(ref frames, samples / 2);
                if (localPeak > peak)
                {
                    peak = localPeak;
                }
                carry = total - usable;
                Array.Copy(bytes, usable, bytes, 0, carry);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // parec was stopped
        }
        lock (sync)
        {
            if (running && parec == p)
            {
                // parec ended by itself (sound server restarted, output gone): try again
                Log.Warn($"Захват {device} прервался, перезапуск");
                parec = null;
                current = null;
                Task.Delay(1000).ContinueWith(_ =>
                {
                    lock (sync)
                    {
                        if (running && parec == null)
                        {
                            Launch();
                        }
                    }
                });
            }
        }
    }

    public void Read(short[] pcm)
    {
        buffer.Read(mix, 0, mix.Length);
        for (int i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)Math.Clamp((int)MathF.Round(mix[i] * 32767f), short.MinValue, short.MaxValue);
        }
    }

    public string Status()
    {
        long f = Interlocked.Exchange(ref frames, 0);
        int p = peak;
        peak = 0;
        return $"{current ?? "—"} кадров {f}, пик {p}";
    }

    public void Dispose() => Stop();
}
