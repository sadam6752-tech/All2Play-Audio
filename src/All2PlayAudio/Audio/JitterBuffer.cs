using NAudio.Wave;

namespace All2PlayAudio.Audio;

/// <summary>
/// Stereo float samples between the capture thread and the sender. It never runs dry: when there is nothing (silence,
/// the loopback stream delivers nothing then) it hands out zeros and waits until <c>prefill</c> is there again, and it
/// drops the oldest samples when the sound card runs faster than the sender.
/// </summary>
public sealed class JitterBuffer : ISampleProvider
{
    private readonly float[] ring;
    private readonly int prefill;
    private readonly int max;
    private readonly object sync = new();
    private int read;
    private int count;
    private bool starving = true;

    public WaveFormat WaveFormat { get; }

    public JitterBuffer(int sampleRate)
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
        ring = new float[sampleRate * 2 * 2];       // 2 s
        prefill = sampleRate * 2 * 60 / 1000;       // 60 ms
        max = sampleRate * 2 * 250 / 1000;          // 250 ms
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        lock (sync)
        {
            foreach (var s in samples)
            {
                int write = (read + count) % ring.Length;
                ring[write] = s;
                if (count < ring.Length)
                {
                    count++;
                }
                else
                {
                    read = (read + 1) % ring.Length;
                }
            }
            if (count > max)
            {
                int drop = (count - prefill) & ~1;
                read = (read + drop) % ring.Length;
                count -= drop;
            }
        }
    }

    public int Read(float[] buffer, int offset, int wanted)
    {
        lock (sync)
        {
            if (starving && count >= prefill)
            {
                starving = false;
            }
            int n = starving ? 0 : Math.Min(wanted, count) & ~1;
            for (int i = 0; i < n; i++)
            {
                buffer[offset + i] = ring[read];
                read = (read + 1) % ring.Length;
            }
            count -= n;
            if (n < wanted)
            {
                Array.Clear(buffer, offset + n, wanted - n);
                starving = true;
            }
        }
        return wanted;
    }

    public void Clear()
    {
        lock (sync)
        {
            count = 0;
            starving = true;
        }
    }
}
