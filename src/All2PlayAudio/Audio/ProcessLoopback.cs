using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace All2PlayAudio.Audio;

/// <summary>
/// Captures the sound of one process (and its children) only: the process loopback mode of Windows 10 2004+ /
/// Windows 11 (virtual device "VAD\Process_Loopback"). Delivers 44.1 kHz stereo 16 bit, the format AirPlay uses.
/// </summary>
public sealed class ProcessLoopback : IDisposable
{
    private const string VirtualDevice = "VAD\\Process_Loopback";
    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");

    private readonly AudioClient client;
    private readonly AudioCaptureClient capture;
    private readonly Thread thread;
    private volatile bool running = true;

    private long framesSinceReport;
    private volatile int peakSinceReport;

    public int ProcessId { get; }

    /// <summary>Frames and peak level since the last call (for the status line of the log).</summary>
    public (long Frames, int Peak) TakeStats()
    {
        long frames = Interlocked.Exchange(ref framesSinceReport, 0);
        int peak = peakSinceReport;
        peakSinceReport = 0;
        return (frames, peak);
    }
    public WaveFormat WaveFormat { get; } = new(44100, 16, 2);

    /// <summary>Raw 44.1 kHz stereo 16 bit bytes as they come.</summary>
    public event Action<byte[], int>? DataAvailable;

    private ProcessLoopback(int processId, IAudioClient raw)
    {
        ProcessId = processId;
        client = new AudioClient(raw);
        // the virtual device converts to whatever format is asked for; 200 ms buffer
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback, 2_000_000, 0, WaveFormat, Guid.Empty);
        capture = client.AudioCaptureClient;
        client.Start();
        thread = new Thread(Run) { IsBackground = true, Name = $"Process loopback {processId}" };
        thread.Start();
    }

    /// <param name="processId">Process whose sound is captured</param>
    /// <param name="includeTree">With its child processes (browsers play sound in a child)</param>
    public static async Task<ProcessLoopback> StartAsync(int processId, bool includeTree = true)
    {
        // activation from a thread pool (MTA) thread, the completion comes on another one
        var raw = await Task.Run(() => Activate(processId, includeTree)).ConfigureAwait(false);
        return new ProcessLoopback(processId, raw);
    }

    private static async Task<IAudioClient> Activate(int processId, bool includeTree)
    {
        var activation = new ActivationParams
        {
            ActivationType = 1, // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
            TargetProcessId = (uint)processId,
            LoopbackMode = includeTree ? 0 : 1, // INCLUDE_TARGET_PROCESS_TREE / EXCLUDE
        };
        int size = Marshal.SizeOf<ActivationParams>();
        IntPtr blob = Marshal.AllocHGlobal(size);
        IntPtr variant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());
        try
        {
            Marshal.StructureToPtr(activation, blob, false);
            Marshal.StructureToPtr(new PropVariantBlob { vt = 65 /* VT_BLOB */, cbSize = (uint)size, pBlobData = blob }, variant, false);
            var handler = new CompletionHandler();
            ActivateAudioInterfaceAsync(VirtualDevice, IidAudioClient, variant, handler, out _);
            return await handler.Task.ConfigureAwait(false);
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(blob);
        }
    }

    private void Run()
    {
        var buffer = new byte[44100 * 4];
        int frameSize = WaveFormat.BlockAlign;
        while (running)
        {
            try
            {
                int packet = capture.GetNextPacketSize();
                if (packet == 0)
                {
                    Thread.Sleep(5);
                    continue;
                }
                while (packet != 0)
                {
                    IntPtr data = capture.GetBuffer(out int frames, out AudioClientBufferFlags flags);
                    int bytes = frames * frameSize;
                    if (bytes > buffer.Length)
                    {
                        buffer = new byte[bytes];
                    }
                    if ((flags & AudioClientBufferFlags.Silent) != 0)
                    {
                        Array.Clear(buffer, 0, bytes);
                    }
                    else
                    {
                        Marshal.Copy(data, buffer, 0, bytes);
                    }
                    capture.ReleaseBuffer(frames);
                    Interlocked.Add(ref framesSinceReport, frames);
                    int peak = 0;
                    for (int i = 0; i + 1 < bytes; i += 2)
                    {
                        peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(buffer, i)));
                    }
                    if (peak > peakSinceReport)
                    {
                        peakSinceReport = peak;
                    }
                    DataAvailable?.Invoke(buffer, bytes);
                    packet = capture.GetNextPacketSize();
                }
            }
            catch (Exception e)
            {
                Log.Warn($"Захват процесса {ProcessId}: {e.Message}");
                Thread.Sleep(200);
            }
        }
    }

    public void Dispose()
    {
        running = false;
        thread.Join(500);
        try
        {
            client.Stop();
        }
        catch
        {
            // already gone
        }
        client.Dispose();
    }

    // ---------------------------------------------------------------- interop

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int LoopbackMode;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariantBlob
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint cbSize;
        [FieldOffset(16)] public IntPtr pBlobData;
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        IntPtr activationParams,
        IActivateCompletionHandler completionHandler,
        out IActivateAsyncOperation operation);

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateCompletionHandler
    {
        void ActivateCompleted(IActivateAsyncOperation operation);
    }

    /// <summary>Marks the handler as free threaded, which the activation requires.</summary>
    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class CompletionHandler : IActivateCompletionHandler, IAgileObject
    {
        private readonly TaskCompletionSource<IAudioClient> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IAudioClient> Task => tcs.Task;

        public void ActivateCompleted(IActivateAsyncOperation operation)
        {
            try
            {
                operation.GetActivateResult(out int hr, out object result);
                if (hr < 0)
                {
                    tcs.SetException(Marshal.GetExceptionForHR(hr) ?? new COMException("Activate", hr));
                }
                else
                {
                    tcs.SetResult((IAudioClient)result);
                }
            }
            catch (Exception e)
            {
                tcs.TrySetException(e);
            }
        }
    }
}
