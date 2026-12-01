using System.Runtime.InteropServices;
using All2PlayAudio.Audio;
using All2PlayAudio.Raop;

namespace All2PlayAudio;

/// <summary>
/// Paces the stream: every 352 samples (8 ms) it takes the captured sound, makes one ALAC frame and sends it to every
/// connected receiver with the same RTP time, so several receivers play in sync.
/// </summary>
public sealed class Streamer : IDisposable
{
    private readonly IPcmSource source;
    private readonly List<RaopSession> sessions = [];
    private readonly object sync = new();
    private readonly uint rtpBase = (uint)Random.Shared.Next();
    private Thread? thread;
    private volatile bool running;
    private long packetIndex;

    public Streamer(IPcmSource source) => this.source = source;

    /// <summary>RTP time of the next packet (for RECORD of a new session).</summary>
    public uint NextRtp => unchecked(rtpBase + (uint)(Interlocked.Read(ref packetIndex) * Alac.FrameLength));

    public int Count
    {
        get
        {
            lock (sync)
            {
                return sessions.Count;
            }
        }
    }

    /// <summary>Starts capture and pacing, before the first session connects (so NextRtp is meaningful).</summary>
    public void EnsureRunning()
    {
        lock (sync)
        {
            if (running)
            {
                return;
            }
            running = true;
            source.Start();
            thread = new Thread(Run) { IsBackground = true, Name = "AirPlay sender", Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }
    }

    public void Add(RaopSession s)
    {
        lock (sync)
        {
            sessions.Add(s);
        }
    }

    public void Remove(RaopSession s)
    {
        lock (sync)
        {
            sessions.Remove(s);
        }
    }

    /// <summary>Stops capture and pacing when nobody listens.</summary>
    public void StopIfIdle(bool connecting)
    {
        lock (sync)
        {
            if (sessions.Count > 0 || connecting || !running)
            {
                return;
            }
            running = false;
        }
        thread?.Join(1000);
        source.Stop();
    }

    private long statPackets;
    private long statSilent;
    private int statPeak;

    /// <summary>Every 30 s: what went out (level, silent packets), what the capture got, how each device is.</summary>
    private void LogStatus()
    {
        string capture = source.Status();
        RaopSession[] current;
        lock (sync)
        {
            current = [.. sessions];
        }
        Log.Info($"Состояние: отправлено пакетов {statPackets}, из них тишина {statSilent}, пик {statPeak} | " +
                 $"захват: {capture} | {string.Join("; ", current.Select(s => s.Status()))}");
        statPackets = statSilent = 0;
        statPeak = 0;
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);

    private void Run()
    {
        if (OperatingSystem.IsWindows())
        {
            timeBeginPeriod(1); // 1 ms sleeps (Linux has them anyway)
        }
        try
        {
            var pcm = new short[Alac.FrameLength * 2];
            const double packetSeconds = (double)Alac.FrameLength / Alac.SampleRate;
            double start = NtpClock.Seconds - Interlocked.Read(ref packetIndex) * packetSeconds;
            double lastSync = -10;
            double lastStatus = NtpClock.Seconds;
            while (running)
            {
                long n = Interlocked.Read(ref packetIndex);
                double due = start + n * packetSeconds;
                double now = NtpClock.Seconds;
                if (now < due)
                {
                    if (due - now > 0.0015)
                    {
                        Thread.Sleep(1);
                    }
                    else
                    {
                        Thread.Yield();
                    }
                    continue;
                }
                if (now - due > 0.5)
                {
                    Log.Warn($"Отправка отстала на {now - due:0.00} с, синхронизирую заново");
                    start = now - n * packetSeconds;
                }
                source.Read(pcm);
                int packetPeak = 0;
                foreach (var v in pcm)
                {
                    packetPeak = Math.Max(packetPeak, Math.Abs((int)v));
                }
                statPackets++;
                statPeak = Math.Max(statPeak, packetPeak);
                if (packetPeak < 30)
                {
                    statSilent++;
                }
                if (now - lastStatus >= 30)
                {
                    LogStatus();
                    lastStatus = now;
                }
                var frame = Alac.EscapeFrame(pcm);
                uint rtp = unchecked(rtpBase + (uint)(n * Alac.FrameLength));
                bool syncNow = now - lastSync >= 1.0;
                RaopSession[] current;
                lock (sync)
                {
                    current = [.. sessions];
                }
                foreach (var s in current)
                {
                    if (syncNow || s.NeedsFirstSync)
                    {
                        s.SendSync(rtp);
                    }
                    s.SendAudio(rtp, frame);
                }
                if (syncNow)
                {
                    lastSync = now;
                }
                Interlocked.Increment(ref packetIndex);
            }
        }
        catch (Exception e)
        {
            Log.Error($"Поток отправки: {e}");
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                timeEndPeriod(1);
            }
        }
    }

    public void Dispose()
    {
        running = false;
        thread?.Join(1000);
        RaopSession[] all;
        lock (sync)
        {
            all = [.. sessions];
            sessions.Clear();
        }
        foreach (var s in all)
        {
            s.Stop();
        }
        source.Dispose();
    }
}

