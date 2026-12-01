namespace All2PlayAudio.Audio;

/// <summary>Where the sound comes from: 352 stereo samples at 44.1 kHz per call.</summary>
public interface IPcmSource : IDisposable
{
    void Start();
    void Stop();
    void Read(short[] pcm);

    /// <summary>For the status line of the log: what is captured.</summary>
    string Status() => "весь звук";
}

/// <summary>A sine (for the test mode).</summary>
public sealed class SineSource(double hz = 441, short amplitude = 10000) : IPcmSource
{
    private long n;

    public void Start() { }
    public void Stop() { }

    public void Read(short[] pcm)
    {
        for (int i = 0; i < pcm.Length / 2; i++, n++)
        {
            short v = (short)Math.Round(amplitude * Math.Sin(2 * Math.PI * hz * n / Raop.Alac.SampleRate));
            pcm[2 * i] = v;
            pcm[2 * i + 1] = v;
        }
    }

    public void Dispose() { }
}
