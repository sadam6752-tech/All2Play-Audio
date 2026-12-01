namespace All2PlayAudio.Raop;

/// <summary>
/// ALAC frames in the "escape" form: the samples go uncompressed, so no ALAC encoder is needed. Every AirPlay 1
/// receiver decodes them like any other ALAC frame (352 stereo samples, 16 bit, 44.1 kHz).
/// </summary>
public static class Alac
{
    public const int FrameLength = 352;
    public const int SampleRate = 44100;

    /// <summary>The fmtp line of the SDP that matches these frames.</summary>
    public const string Fmtp = "352 0 16 40 10 14 2 255 0 0 44100";

    /// <param name="samples">Interleaved stereo samples (2 × frame count)</param>
    public static byte[] EscapeFrame(ReadOnlySpan<short> samples)
    {
        int count = samples.Length / 2;
        bool partial = count != FrameLength;
        var w = new BitWriter(8 + count * 4 + 8);
        w.Write(1, 3);   // element: CPE (stereo pair)
        w.Write(0, 4);   // element instance tag
        w.Write(0, 12);  // unused
        w.Write(partial ? 1u : 0u, 1); // frame carries its sample count
        w.Write(0, 2);   // bytes shifted
        w.Write(1, 1);   // escape: uncompressed
        if (partial)
        {
            w.Write((uint)count, 32);
        }
        for (int i = 0; i < count * 2; i++)
        {
            w.Write((ushort)samples[i], 16);
        }
        w.Write(7, 3);   // end
        return w.ToArray();
    }

    private sealed class BitWriter(int bytes)
    {
        private readonly byte[] buffer = new byte[bytes];
        private int bit;

        public void Write(uint value, int bits)
        {
            for (int i = bits - 1; i >= 0; i--)
            {
                if (((value >> i) & 1) != 0)
                {
                    buffer[bit >> 3] |= (byte)(0x80 >> (bit & 7));
                }
                bit++;
            }
        }

        public byte[] ToArray() => buffer.AsSpan(0, (bit + 7) >> 3).ToArray();
    }
}
