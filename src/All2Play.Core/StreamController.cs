using All2PlayAudio.Audio;
using All2PlayAudio.Discovery;
using All2PlayAudio.Raop;

namespace All2PlayAudio;

/// <summary>
/// What the Windows and the Linux tray apps share: the receivers found, connecting (with password, retries and
/// automatic reconnecting), the volume and the stream. Its state belongs to the UI thread: everything from other
/// threads comes back through <c>post</c>; methods are called on the UI thread.
/// </summary>
public sealed class StreamController : IDisposable
{
    private readonly Action<Action> post;
    private readonly Settings settings;
    private readonly Streamer streamer;
    private readonly Dictionary<string, RaopSession> active = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> connecting = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> autoTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> resuming = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> lastResume = new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTime started = DateTime.Now;
    private bool disposed;

    public const string AppTitle = "All2Play Audio";

    /// <summary>Version without the build hash ("0.5.0", not "0.5.0+abc…").</summary>
    public static string AppVersion =>
        (typeof(StreamController).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0]
        ?? "?";

    public MdnsBrowser Browser { get; } = new();

    /// <summary>Devices, connections or the stream changed: rebuild the menu, the icon, the local mute.</summary>
    public event Action? Changed;

    /// <summary>A message for the user (title, text, is it an error).</summary>
    public Action<string, string, bool>? Notify { get; set; }

    /// <summary>Asks for the password of a device: null = cancelled.</summary>
    public Func<string, Task<(string Password, bool Remember)?>>? AskPassword { get; set; }

    /// <param name="post">Runs an action on the UI thread (queued)</param>
    public StreamController(Settings settings, IPcmSource source, Action<Action> post)
    {
        this.settings = settings;
        this.post = post;
        streamer = new Streamer(source);
        RaopSession.RememberAirPlay2(settings.AirPlay2Devices);
        RaopSession.AirPlay2Learned += OnAirPlay2Learned;
        Browser.Changed += () => post(() =>
        {
            if (!disposed)
            {
                Changed?.Invoke();
                AutoReconnect();
            }
        });
    }

    public void Start() => Browser.Start();

    public IReadOnlyList<AirPlayDevice> Devices => Browser.Devices;
    public bool IsActive(string instance) => active.ContainsKey(instance);
    public bool IsConnecting(string instance) => connecting.Contains(instance);
    public bool IsStreaming => active.Count > 0;

    /// <summary>Devices that stream (also those that dropped out of discovery meanwhile).</summary>
    public IReadOnlyList<AirPlayDevice> ActiveDevices => active.Values.Select(s => s.Device).ToList();

    /// <summary>Tooltip of the tray icon.</summary>
    public string Tooltip => active.Count > 0
        ? "AirPlay → " + string.Join(", ", active.Values.Select(s => s.Device.Name))
        : $"{AppTitle} {AppVersion}";

    private void OnAirPlay2Learned(string instance) => post(() =>
    {
        if (!settings.AirPlay2Devices.Contains(instance, StringComparer.OrdinalIgnoreCase))
        {
            settings.AirPlay2Devices.Add(instance);
            settings.Save();
        }
    });

    /// <summary>0 … 100, saved and sent to all receivers.</summary>
    public void SetVolume(int volume)
    {
        settings.Volume = Math.Clamp(volume, 0, 100);
        settings.Save();
        int v = settings.Volume;
        foreach (var s in active.Values.ToList())
        {
            Task.Run(() => s.SetVolume(v));
        }
    }

    /// <summary>A click on a device: connect or stop.</summary>
    public void Toggle(AirPlayDevice d)
    {
        if (active.Remove(d.Instance, out var s))
        {
            streamer.Remove(s);
            settings.LastDevices.Remove(d.Instance);
            settings.Save();
            Task.Run(s.Stop);
            Log.Info($"Остановлено: {d.Name}");
            AfterChange();
        }
        else
        {
            _ = Connect(d, interactive: true);
        }
    }

    public void StopAll()
    {
        foreach (var s in active.Values.ToList())
        {
            streamer.Remove(s);
            Task.Run(s.Stop);
        }
        active.Clear();
        settings.LastDevices.Clear();
        settings.Save();
        AfterChange();
    }

    /// <summary>
    /// An AirPlay 2 device can stop playing by itself and say so with a remote command (the JBL BAR 800MK2 sends
    /// "pbpr"/"pbal" and goes quiet while the connection stays up). A fresh session brings it back.
    /// </summary>
    private void OnRemoteCommand(RaopSession s, string command) => post(() =>
    {
        if (command is "nitm" or "pitm" || !settings.AutoResume)
        {
            return; // next / previous track: nothing stopped
        }
        var d = s.Device;
        if (!active.TryGetValue(d.Instance, out var current) || current != s || resuming.Contains(d.Instance))
        {
            return;
        }
        if (lastResume.TryGetValue(d.Instance, out var last) && DateTime.Now - last < TimeSpan.FromSeconds(60))
        {
            Log.Info($"{d.Name}: команда «{command}», переподключение было меньше минуты назад — пропускаю");
            return;
        }
        lastResume[d.Instance] = DateTime.Now;
        Log.Info($"{d.Name}: устройство остановилось само (команда «{command}»), переподключаю");
        resuming.Add(d.Instance);
        active.Remove(d.Instance);
        streamer.Remove(s);
        Task.Run(s.Stop);
        Changed?.Invoke();
        _ = Resume(d);
    });

    private async Task Resume(AirPlayDevice d)
    {
        try
        {
            foreach (int wait in new[] { 3, 5, 10, 20, 30 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait));
                if (disposed || active.ContainsKey(d.Instance) || !settings.LastDevices.Contains(d.Instance))
                {
                    return; // connected by hand meanwhile, or stopped by the user
                }
                var fresh = Browser.Devices.FirstOrDefault(x => x.Instance.Equals(d.Instance, StringComparison.OrdinalIgnoreCase)) ?? d;
                await Connect(fresh, interactive: false, quiet: true);
                if (active.ContainsKey(d.Instance))
                {
                    Log.Info($"{d.Name}: снова играет");
                    return;
                }
            }
            Log.Warn($"{d.Name}: переподключиться не удалось");
            Notify?.Invoke(L.Disconnected(d.Name), "", false);
        }
        finally
        {
            resuming.Remove(d.Instance);
            AfterChange();
        }
    }

    private async Task Connect(AirPlayDevice d, bool interactive, bool quiet = false)
    {
        if (disposed || connecting.Contains(d.Instance) || active.ContainsKey(d.Instance))
        {
            return;
        }
        connecting.Add(d.Instance);
        Changed?.Invoke();
        streamer.EnsureRunning();
        string? password = settings.GetPassword(d.Instance);
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var s = new RaopSession(d);
                try
                {
                    int volume = settings.Volume;
                    await Task.Run(() => s.Connect(streamer.NextRtp, volume, password));
                    s.Failed += OnSessionFailed;
                    s.RemoteCommand += OnRemoteCommand;
                    active[d.Instance] = s;
                    streamer.Add(s);
                    if (!settings.LastDevices.Contains(d.Instance))
                    {
                        settings.LastDevices.Add(d.Instance);
                        settings.Save();
                    }
                    return;
                }
                catch (PasswordRequiredException)
                {
                    s.Dispose();
                    if (!interactive || AskPassword == null)
                    {
                        Notify?.Invoke(d.Name, L.NeedsPasswordHint, false);
                        return;
                    }
                    var answer = await AskPassword(d.Name);
                    if (answer == null)
                    {
                        return;
                    }
                    password = answer.Value.Password;
                    if (answer.Value.Remember)
                    {
                        settings.SetPassword(d.Instance, password);
                    }
                }
                catch (Exception e)
                {
                    s.Dispose();
                    if (quiet)
                    {
                        Log.Warn($"{d.Name}: {e.Message}");
                        return;
                    }
                    string message = e.Message;
                    if (d.Address != null && !MdnsBrowser.InLocalSubnet(d.Address))
                    {
                        message += $" — {L.OtherNetwork}";
                    }
                    Log.Error($"{d.Name}: {message}");
                    Notify?.Invoke(L.ConnectFailed(d.Name), message, true);
                    return;
                }
            }
        }
        finally
        {
            connecting.Remove(d.Instance);
            AfterChange();
        }
    }

    private void OnSessionFailed(RaopSession s, string message) => post(() =>
    {
        if (active.TryGetValue(s.Device.Instance, out var current) && current == s)
        {
            active.Remove(s.Device.Instance);
            streamer.Remove(s);
            Task.Run(s.Dispose);
            Notify?.Invoke(L.Disconnected(s.Device.Name), message, false);
            AfterChange();
        }
    });

    private void AfterChange()
    {
        if (disposed)
        {
            return;
        }
        streamer.StopIfIdle(connecting.Count > 0 || resuming.Count > 0);
        Changed?.Invoke();
    }

    private void AutoReconnect()
    {
        if (!settings.Reconnect || DateTime.Now - started > TimeSpan.FromMinutes(3))
        {
            return;
        }
        foreach (var d in Browser.Devices)
        {
            if (settings.LastDevices.Contains(d.Instance) && autoTried.Add(d.Instance))
            {
                Log.Info($"Автоподключение: {d.Name}");
                _ = Connect(d, interactive: false);
            }
        }
    }

    /// <summary>Stops every session (TEARDOWN, up to 3 s), discovery and the stream.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        RaopSession.AirPlay2Learned -= OnAirPlay2Learned;
        var sessions = active.Values.ToList();
        active.Clear();
        foreach (var s in sessions)
        {
            streamer.Remove(s);
        }
        Task.WaitAll([.. sessions.Select(s => Task.Run(s.Stop))], 3000);
        Browser.Dispose();
        streamer.Dispose();
    }
}
