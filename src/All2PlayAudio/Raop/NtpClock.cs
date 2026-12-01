using System.Diagnostics;

namespace All2PlayAudio.Raop;

/// <summary>A monotonic clock, also as NTP timestamp (seconds since 1900 in 32.32 fixed point).</summary>
public static class NtpClock
{
    private static readonly long StartStamp = Stopwatch.GetTimestamp();
    private static readonly double StartNtpSeconds = (DateTime.UtcNow - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

    /// <summary>Seconds since the program started (monotonic).</summary>
    public static double Seconds => (Stopwatch.GetTimestamp() - StartStamp) / (double)Stopwatch.Frequency;

    public static ulong Now() => ToNtp(StartNtpSeconds + Seconds);

    public static ulong ToNtp(double seconds)
    {
        ulong whole = (ulong)Math.Floor(seconds);
        ulong fraction = (ulong)((seconds - Math.Floor(seconds)) * 4294967296.0);
        return (whole << 32) | (fraction & 0xffffffff);
    }
}
