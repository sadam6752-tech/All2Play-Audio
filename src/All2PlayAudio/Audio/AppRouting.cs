using System.Runtime.InteropServices;

namespace All2PlayAudio.Audio;

/// <summary>
/// The output device of a single process, as "Settings → Sound → Volume mixer" sets it (and EarTrumpet does it):
/// the undocumented Windows.Media.Internal.AudioPolicyConfig factory. Windows keeps the choice per program.
/// </summary>
public static class AppRouting
{
    private const string RenderInterface = "{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private static readonly Guid Iid21H2 = new("ab3d4648-e242-459f-b02f-541c70306324");
    private static readonly Guid IidOld = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");
    private static IAudioPolicyConfigFactory? factory;
    private static bool failed;
    private static readonly Dictionary<int, string> lastResult = [];

    /// <summary>Sends the sound of a process to a device (MMDevice id), or back to the default with null.</summary>
    public static bool SetOutput(int processId, string? deviceId)
    {
        var f = Factory();
        if (f == null)
        {
            return false;
        }
        IntPtr h = IntPtr.Zero;
        try
        {
            if (deviceId != null)
            {
                string path = $@"\\?\SWD#MMDEVAPI#{deviceId}#{RenderInterface}";
                Check(WindowsCreateString(path, path.Length, out h));
            }
            // multimedia and console: what players use
            int hr1 = f.SetPersistedDefaultAudioEndpoint((uint)processId, 0, 1, h);
            int hr2 = f.SetPersistedDefaultAudioEndpoint((uint)processId, 0, 0, h);
            string check = "";
            if (f.GetPersistedDefaultAudioEndpoint((uint)processId, 0, 1, out IntPtr got) >= 0 && got != IntPtr.Zero)
            {
                check = Marshal.PtrToStringUni(WindowsGetStringRawBuffer(got, out _)) ?? "";
                WindowsDeleteString(got);
            }
            // the same failure every 3 s (process without a sound session yet) is logged once
            string result = $"0x{hr1:X8} 0x{hr2:X8} → «{check}»";
            lock (lastResult)
            {
                if (!lastResult.TryGetValue(processId, out var before) || before != result)
                {
                    lastResult[processId] = result;
                    Log.Debug($"AudioPolicyConfig {processId}: {result}");
                }
            }
            return hr1 >= 0 && hr2 >= 0;
        }
        catch (Exception e)
        {
            Log.Warn($"Перенаправление процесса {processId}: {e.Message}");
            return false;
        }
        finally
        {
            if (h != IntPtr.Zero)
            {
                WindowsDeleteString(h);
            }
        }
    }

    private static IAudioPolicyConfigFactory? Factory()
    {
        if (factory != null || failed)
        {
            return factory;
        }
        const string name = "Windows.Media.Internal.AudioPolicyConfig";
        IntPtr hName = IntPtr.Zero;
        try
        {
            Check(WindowsCreateString(name, name.Length, out hName));
            foreach (var iid in new[] { Iid21H2, IidOld })
            {
                var id = iid;
                if (RoGetActivationFactory(hName, ref id, out IntPtr ptr) >= 0 && ptr != IntPtr.Zero)
                {
                    factory = (IAudioPolicyConfigFactory)Marshal.GetObjectForIUnknown(ptr);
                    Marshal.Release(ptr);
                    if (iid == IidOld)
                    {
                        Log.Warn("AudioPolicyConfig: старая версия Windows, перенаправление может не работать");
                    }
                    return factory;
                }
            }
            failed = true;
            Log.Warn("AudioPolicyConfig недоступен — перенаправление приложений не работает");
        }
        catch (Exception e)
        {
            failed = true;
            Log.Warn($"AudioPolicyConfig: {e.Message}");
        }
        finally
        {
            if (hName != IntPtr.Zero)
            {
                WindowsDeleteString(hName);
            }
        }
        return null;
    }

    private static void Check(int hr)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", PreserveSig = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    /// <summary>
    /// The factory interface (IInspectable based: the first three slots are IInspectable's, declared here as
    /// placeholders because .NET has no IInspectable COM interop any more). The order follows the Windows build
    /// 21H2+ layout that EarTrumpet uses.
    /// </summary>
    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioPolicyConfigFactory
    {
        int GetIids();
        int GetRuntimeClassName();
        int GetTrustLevel();
        int AddCtxVolumeChange();
        int RemoveCtxVolumeChanged();
        int AddRingerVibrateStateChanged();
        int RemoveRingerVibrateStateChange();
        int SetVolumeGroupGainForId();
        int GetVolumeGroupGainForId();
        int GetActiveVolumeGroupForEndpointId();
        int GetVolumeGroupsForEndpoint();
        int GetCurrentVolumeContext();
        int SetVolumeGroupMuteForId();
        int GetVolumeGroupMuteForId();
        int SetRingerVibrateState();
        int GetRingerVibrateState();
        int SetPreferredChatApplication();
        int ResetPreferredChatApplication();
        int GetPreferredChatApplication();
        int GetCurrentChatApplications();
        int AddChatContextChanged();
        int RemoveChatContextChanged();

        [PreserveSig]
        int SetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, IntPtr deviceId);

        [PreserveSig]
        int GetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, out IntPtr deviceId);

        [PreserveSig]
        int ClearAllPersistedApplicationDefaultEndpoints();
    }
}
