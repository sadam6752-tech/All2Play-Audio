using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using All2PlayAudio.Raop;

namespace All2PlayAudio.Audio;

/// <summary>
/// Everything the default output device plays (WASAPI loopback), as 44.1 kHz stereo 16 bit. Follows the default device
/// when it changes.
/// </summary>
public sealed class LoopbackSource : IPcmSource, IMMNotificationClient
{
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private readonly MMDeviceEnumerator enumerator = new();
    private readonly object sync = new();
    private WasapiLoopbackCapture? capture;
    private JitterBuffer? buffer;
    private ISampleProvider? output;
    private float[] convert = new float[4096];
    private readonly float[] readBuffer = new float[Alac.FrameLength * 2];
    private bool running;
    private bool registered;

    public string DeviceName { get; private set; } = "";

    public void Start()
    {
        lock (sync)
        {
            if (running)
            {
                return;
            }
            running = true;
            if (!registered)
            {
                enumerator.RegisterEndpointNotificationCallback(this);
                registered = true;
            }
            OpenCapture();
        }
    }

    public void Stop()
    {
        lock (sync)
        {
            running = false;
            CloseCapture();
        }
    }

    private void OpenCapture()
    {
        CloseCapture();
        try
        {
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            DeviceName = device.FriendlyName;
            var c = new WasapiLoopbackCapture(device);
            var fmt = c.WaveFormat;
            var jb = new JitterBuffer(fmt.SampleRate);
            buffer = jb;
            output = fmt.SampleRate == Alac.SampleRate ? jb : new WdlResamplingSampleProvider(jb, Alac.SampleRate);
            c.DataAvailable += (_, e) => OnData(c, jb, e.Buffer, e.BytesRecorded);
            c.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null)
                {
                    Log.Warn($"Захват остановлен: {e.Exception.Message}");
                    ScheduleRestart();
                }
            };
            c.StartRecording();
            capture = c;
            Log.Info($"Захват звука: «{DeviceName}», {fmt.SampleRate} Гц, {fmt.Channels} кан., {fmt.BitsPerSample} бит, {fmt.Encoding}");
        }
        catch (Exception e)
        {
            Log.Error($"Захват звука не запустился: {e.Message}");
            buffer = null;
            output = null;
        }
    }

    private void CloseCapture()
    {
        var c = capture;
        capture = null;
        if (c != null)
        {
            try
            {
                c.StopRecording();
            }
            catch
            {
                // ignore
            }
            c.Dispose();
        }
        buffer?.Clear();
    }

    private void OnData(WasapiLoopbackCapture c, JitterBuffer jb, byte[] data, int bytes)
    {
        var fmt = c.WaveFormat;
        int channels = fmt.Channels;
        int bytesPerSample = fmt.BitsPerSample / 8;
        int frames = bytes / (bytesPerSample * channels);
        if (frames == 0)
        {
            return;
        }
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat
                       || (fmt is WaveFormatExtensible ext && ext.SubFormat == FloatSubFormat);
        if (convert.Length < frames * 2)
        {
            convert = new float[frames * 2];
        }
        for (int f = 0; f < frames; f++)
        {
            int baseOffset = f * channels * bytesPerSample;
            float l = Sample(data, baseOffset, bytesPerSample, isFloat);
            float r = channels > 1 ? Sample(data, baseOffset + bytesPerSample, bytesPerSample, isFloat) : l;
            convert[2 * f] = l;
            convert[2 * f + 1] = r;
        }
        jb.Write(convert.AsSpan(0, frames * 2));
    }

    private static float Sample(byte[] d, int o, int size, bool isFloat)
    {
        if (isFloat && size == 4)
        {
            return BitConverter.ToSingle(d, o);
        }
        return size switch
        {
            2 => BitConverter.ToInt16(d, o) / 32768f,
            3 => ((d[o] << 8) | (d[o + 1] << 16) | (d[o + 2] << 24)) / 2147483648f,
            4 => BitConverter.ToInt32(d, o) / 2147483648f,
            _ => 0f,
        };
    }

    /// <summary>The next 352 stereo samples at 44.1 kHz (zeros when nothing plays).</summary>
    public void Read(short[] pcm)
    {
        var o = output;
        if (o == null)
        {
            Array.Clear(pcm);
            return;
        }
        int n;
        try
        {
            n = o.Read(readBuffer, 0, readBuffer.Length);
        }
        catch
        {
            n = 0;
        }
        for (int i = 0; i < pcm.Length; i++)
        {
            float v = i < n ? readBuffer[i] : 0f;
            pcm[i] = (short)Math.Clamp((int)MathF.Round(v * 32767f), short.MinValue, short.MaxValue);
        }
    }

    private int restartPending;

    private void ScheduleRestart()
    {
        if (Interlocked.Exchange(ref restartPending, 1) == 1)
        {
            return;
        }
        Task.Delay(500).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref restartPending, 0);
            lock (sync)
            {
                if (running)
                {
                    OpenCapture();
                }
            }
        });
    }

    // IMMNotificationClient
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia)
        {
            Log.Info("Устройство вывода по умолчанию изменилось");
            ScheduleRestart();
        }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        Stop();
        if (registered)
        {
            try
            {
                enumerator.UnregisterEndpointNotificationCallback(this);
            }
            catch
            {
                // ignore
            }
        }
        enumerator.Dispose();
    }
}

