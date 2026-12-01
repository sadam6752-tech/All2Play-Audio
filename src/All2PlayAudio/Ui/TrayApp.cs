using System.Diagnostics;
using System.Reflection;
using All2PlayAudio.Audio;
using All2PlayAudio.Discovery;
using All2PlayAudio.Raop;
using NAudio.CoreAudioApi;

namespace All2PlayAudio.Ui;

/// <summary>The tray icon with its menu: AirPlay devices of the network, volume and options.</summary>
public sealed class TrayApp : ApplicationContext
{
    private static readonly Color IdleColor = Color.FromArgb(120, 120, 120);
    private static readonly Color ActiveColor = Color.FromArgb(0, 122, 255);

    private readonly Settings settings = Settings.Load();
    private readonly Control marshal = new();
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly MdnsBrowser browser = new();
    private readonly SwitchableSource source = new(new LoopbackSource(), new AppsSource());
    private readonly Streamer streamer;
    private readonly Dictionary<string, RaopSession> active = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> connecting = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> autoTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly Icon idleIcon = TrayIcons.Create(IdleColor);
    private readonly Icon activeIcon = TrayIcons.Create(ActiveColor);
    private readonly ToolStripSeparator devicesEnd = new();
    private readonly TrackBar volumeBar;
    private readonly ToolStripLabel volumeLabel = new();
    private readonly System.Windows.Forms.Timer volumeDebounce = new() { Interval = 250 };
    private readonly DateTime started = DateTime.Now;
    private bool? mutedBefore;
    private readonly HashSet<string> resuming = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> lastResume = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Version without the build hash ("0.3.4", not "0.3.4+abc…").</summary>
    public static string AppVersion => Application.ProductVersion.Split('+')[0];

    public const string AppTitle = "All2Play Audio";

    public TrayApp()
    {
        Log.Verbose = settings.VerboseLog;
        L.Set(settings.Language);
        Log.Info($"{AppTitle} {AppVersion} запущен");
        _ = marshal.Handle; // a real window, so BeginInvoke reaches the UI thread (CreateControl does nothing for a hidden control)
        streamer = new Streamer(source);
        RaopSession.RememberAirPlay2(settings.AirPlay2Devices);
        RaopSession.AirPlay2Learned += instance => OnUi(() =>
        {
            if (!settings.AirPlay2Devices.Contains(instance, StringComparer.OrdinalIgnoreCase))
            {
                settings.AirPlay2Devices.Add(instance);
                settings.Save();
            }
        });
        source.Apps.Configure(settings.SourceApps, settings.SilentDevice);
        source.Use(settings.SourceMode == "apps");
        var leftover = settings.SourceApps.ToList();
        Task.Run(() => AppsSource.ResetRouting(leftover)); // in case the last run ended without putting them back

        volumeBar = new TrackBar
        {
            Minimum = 0, Maximum = 100, TickFrequency = 10, Value = Math.Clamp(settings.Volume, 0, 100),
            Width = 200, AutoSize = false, Height = 32, BackColor = SystemColors.Menu,
        };
        volumeBar.ValueChanged += (_, _) =>
        {
            settings.Volume = volumeBar.Value;
            UpdateVolumeLabel();
            volumeDebounce.Stop();
            volumeDebounce.Start();
        };
        volumeDebounce.Tick += (_, _) =>
        {
            volumeDebounce.Stop();
            settings.Save();
            int v = settings.Volume;
            foreach (var s in active.Values.ToList())
            {
                Task.Run(() => s.SetVolume(v));
            }
        };
        UpdateVolumeLabel();

        BuildMenu();
        menu.Opening += (_, _) =>
        {
            browser.Refresh();
            RebuildDevices();
        };

        tray = new NotifyIcon
        {
            Icon = idleIcon,
            Text = $"{AppTitle} {AppVersion}",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseUp += (_, e) =>
        {
            Log.Debug($"Трей: щелчок {e.Button}");
            if (e.Button == MouseButtons.Left)
            {
                ShowMenu();
            }
        };
        menu.Opened += (_, _) => Log.Debug("Меню открыто");
        menu.Closed += (_, e) => Log.Debug($"Меню закрыто ({e.CloseReason})");

        browser.Changed += () => OnUi(() =>
        {
            RebuildDevices();
            AutoReconnect();
        });
        browser.Start();
    }

    private void OnUi(Action a)
    {
        if (marshal.IsDisposed)
        {
            return;
        }
        if (marshal.InvokeRequired)
        {
            marshal.BeginInvoke(a);
        }
        else
        {
            a();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Opens the menu on a left click too (WinForms only does it for the right button).</summary>
    private void ShowMenu()
    {
        try
        {
            var show = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
            if (show != null)
            {
                show.Invoke(tray, null);
                return;
            }
            Log.Debug("ShowContextMenu nicht gefunden, öffne selbst");
            SetForegroundWindow(marshal.Handle);
            menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveLeft);
        }
        catch (Exception e)
        {
            Log.Error($"Меню: {e}");
        }
    }

    private void UpdateVolumeLabel() =>
        volumeLabel.Text = settings.Volume == 0 ? L.VolumeOff : L.Volume(settings.Volume);

    /// <summary>All sound or chosen programs, the programs, and the output they are moved away to.</summary>
    private void BuildSourceMenu(ToolStripMenuItem parent)
    {
        parent.DropDownItems.Clear();
        bool appsMode = settings.SourceMode == "apps";
        var all = new ToolStripMenuItem(L.AllSound) { Checked = !appsMode };
        all.Click += (_, _) => SetSourceMode("all");
        var apps = new ToolStripMenuItem(L.SelectedApps) { Checked = appsMode };
        apps.Click += (_, _) => SetSourceMode("apps");
        parent.DropDownItems.Add(all);
        parent.DropDownItems.Add(apps);
        parent.DropDownItems.Add(new ToolStripSeparator());

        parent.DropDownItems.Add(new ToolStripLabel(L.AppsHeader) { Enabled = false });
        var playing = AudioApps.Playing();
        var names = playing.Select(p => p.Name)
            .Concat(settings.SourceApps)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (names.Count == 0)
        {
            parent.DropDownItems.Add(new ToolStripMenuItem(L.NoApps) { Enabled = false });
        }
        foreach (var name in names)
        {
            var title = playing.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Title ?? name;
            bool selected = settings.SourceApps.Contains(name, StringComparer.OrdinalIgnoreCase);
            var item = new ToolStripMenuItem(title == name ? name : $"{title}  ({name})") { Checked = selected };
            var n = name;
            item.Click += (_, _) =>
            {
                // a click toggles the program
                if (settings.SourceApps.RemoveAll(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)) == 0)
                {
                    settings.SourceApps.Add(n);
                }
                settings.Save();
                ApplySource();
            };
            parent.DropDownItems.Add(item);
        }
        parent.DropDownItems.Add(new ToolStripSeparator());

        var silent = new ToolStripMenuItem(L.SilentOutput) { ToolTipText = L.SilentHint };
        var none = new ToolStripMenuItem(L.NoSilent) { Checked = settings.SilentDevice == null };
        none.Click += (_, _) => SetSilentDevice(null);
        silent.DropDownItems.Add(none);
        silent.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (id, deviceName, isDefault) in AudioApps.Outputs())
        {
            var item = new ToolStripMenuItem(isDefault ? $"{deviceName}  {L.CurrentOutput}" : deviceName)
            {
                Checked = id == settings.SilentDevice,
                Enabled = !isDefault,
            };
            var deviceId = id;
            item.Click += (_, _) => SetSilentDevice(deviceId);
            silent.DropDownItems.Add(item);
        }
        parent.DropDownItems.Add(silent);
    }

    private void SetSourceMode(string mode)
    {
        settings.SourceMode = mode;
        if (mode == "apps" && !settings.SilentDeviceChosen)
        {
            // first time: an unused digital output is the natural place to hide the programs
            var pick = AudioApps.Outputs().FirstOrDefault(o => !o.IsDefault &&
                (o.Name.Contains("S/PDIF", StringComparison.OrdinalIgnoreCase) || o.Name.Contains("SPDIF", StringComparison.OrdinalIgnoreCase)));
            settings.SilentDevice = pick.Id;
            settings.SilentDeviceChosen = true;
            Balloon(L.SoundSource, pick.Id != null ? L.SilentAutoPicked(pick.Name) : L.SilentNotChosen, ToolTipIcon.Info);
        }
        settings.Save();
        ApplySource();
    }

    private void SetSilentDevice(string? id)
    {
        settings.SilentDevice = id;
        settings.SilentDeviceChosen = true;
        settings.Save();
        ApplySource();
    }

    private void ApplySource()
    {
        var apps = settings.SourceApps.ToList();
        var device = settings.SilentDevice;
        bool appsMode = settings.SourceMode == "apps";
        Log.Info($"Источник: {(appsMode ? "приложения " + string.Join(", ", apps) : "весь звук")}, немой выход: {device ?? "-"}");
        Task.Run(() =>
        {
            source.Apps.Configure(apps, device);
            source.Use(appsMode);
        });
    }

    private void BuildMenu()
    {
        menu.Items.Clear();
        menu.Items.Add(new ToolStripLabel(L.Devices) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(devicesEnd);
        menu.Items.Add(volumeLabel);
        menu.Items.Add(new ToolStripControlHost(volumeBar) { AutoSize = false, Width = 210, Height = 34 });
        var sourceMenu = new ToolStripMenuItem(L.SoundSource);
        sourceMenu.DropDownItems.Add(new ToolStripMenuItem("…")); // filled when it opens
        sourceMenu.DropDownOpening += (_, _) => BuildSourceMenu(sourceMenu);
        menu.Items.Add(sourceMenu);
        menu.Items.Add(new ToolStripSeparator());

        var mute = new ToolStripMenuItem(L.MuteLocal) { Checked = settings.MuteLocal, CheckOnClick = true };
        mute.CheckedChanged += (_, _) =>
        {
            settings.MuteLocal = mute.Checked;
            settings.Save();
            UpdateLocalMute();
        };
        var reconnect = new ToolStripMenuItem(L.Reconnect) { Checked = settings.Reconnect, CheckOnClick = true };
        reconnect.CheckedChanged += (_, _) =>
        {
            settings.Reconnect = reconnect.Checked;
            settings.Save();
        };
        var autostart = new ToolStripMenuItem(L.Autostart) { CheckOnClick = true };
        try
        {
            autostart.Checked = Settings.Autostart;
        }
        catch
        {
            // registry not readable
        }
        autostart.CheckedChanged += (_, _) =>
        {
            try
            {
                Settings.Autostart = autostart.Checked;
            }
            catch (Exception e)
            {
                Balloon(L.AutostartTitle, e.Message, ToolTipIcon.Error);
            }
        };
        var settingsMenu = new ToolStripMenuItem(L.Settings);
        settingsMenu.DropDownItems.Add(mute);
        settingsMenu.DropDownItems.Add(reconnect);
        var autoResume = new ToolStripMenuItem(L.AutoResume) { Checked = settings.AutoResume, CheckOnClick = true };
        autoResume.CheckedChanged += (_, _) =>
        {
            settings.AutoResume = autoResume.Checked;
            settings.Save();
        };
        settingsMenu.DropDownItems.Add(autoResume);
        settingsMenu.DropDownItems.Add(autostart);
        var verbose = new ToolStripMenuItem(L.VerboseLog) { Checked = settings.VerboseLog, CheckOnClick = true };
        verbose.CheckedChanged += (_, _) =>
        {
            settings.VerboseLog = Log.Verbose = verbose.Checked;
            settings.Save();
        };
        settingsMenu.DropDownItems.Add(verbose);
        var language = new ToolStripMenuItem(L.Language);
        foreach (var code in L.Languages)
        {
            var item = new ToolStripMenuItem(L.LanguageName(code)) { Checked = settings.Language == code };
            item.Click += (_, _) =>
            {
                settings.Language = code;
                settings.Save();
                L.Set(code);
                UpdateVolumeLabel();
                BuildMenu();
            };
            language.DropDownItems.Add(item);
        }
        settingsMenu.DropDownItems.Add(language);
        settingsMenu.DropDownItems.Add(L.OpenLog, null, (_, _) => Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }));
        settingsMenu.DropDownItems.Add(L.ForgetPasswords, null, (_, _) =>
        {
            settings.Passwords.Clear();
            settings.Save();
        });
        menu.Items.Add(settingsMenu);
        menu.Items.Add(L.StopAll, null, (_, _) => StopAll());
        menu.Items.Add(L.Exit, null, (_, _) => Exit());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripLabel($"{AppTitle} · {L.Version(AppVersion)}") { Enabled = false });
        RebuildDevices();
    }

    private void RebuildDevices()
    {
        if (marshal.InvokeRequired)
        {
            marshal.BeginInvoke(RebuildDevices); // the menu belongs to the UI thread
            return;
        }
        int end = menu.Items.IndexOf(devicesEnd);
        for (int i = end - 1; i >= 1; i--)
        {
            menu.Items.RemoveAt(i);
        }
        var devices = browser.Devices;
        int insert = 1;
        if (devices.Count == 0)
        {
            menu.Items.Insert(insert, new ToolStripMenuItem(L.Searching) { Enabled = false });
        }
        foreach (var d in devices)
        {
            bool on = active.ContainsKey(d.Instance);
            bool busy = connecting.Contains(d.Instance);
            var item = new ToolStripMenuItem(busy ? $"{d.Name}  ({L.Connecting})" : d.Name)
            {
                Checked = on,
                Enabled = !busy,
                ToolTipText = $"{d.Address}:{d.Port}  {d.Model}",
            };
            var device = d;
            item.Click += (_, _) => Toggle(device);
            menu.Items.Insert(insert++, item);
        }
        // devices that stream but dropped out of discovery
        foreach (var s in active.Values.Where(s => devices.All(d => !d.Instance.Equals(s.Device.Instance, StringComparison.OrdinalIgnoreCase))))
        {
            var session = s;
            var item = new ToolStripMenuItem(s.Device.Name) { Checked = true };
            item.Click += (_, _) => Toggle(session.Device);
            menu.Items.Insert(insert++, item);
        }
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (tray == null)
        {
            return; // menu built before the icon exists
        }
        tray.Icon = active.Count > 0 ? activeIcon : idleIcon;
        var text = active.Count > 0 ? "AirPlay → " + string.Join(", ", active.Values.Select(s => s.Device.Name)) : $"{AppTitle} {AppVersion}";
        tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private void Toggle(AirPlayDevice d)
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

    /// <summary>
    /// An AirPlay 2 device can stop playing by itself and say so with a remote command (the JBL BAR 800MK2 sends
    /// "pbpr"/"pbal" after some minutes and goes quiet while the connection stays up). A fresh session brings it back.
    /// </summary>
    private void OnRemoteCommand(RaopSession s, string command) => OnUi(() =>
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
        RebuildDevices();
        _ = Resume(d);
    });

    private async Task Resume(AirPlayDevice d)
    {
        try
        {
            foreach (int wait in new[] { 3, 5, 10, 20, 30 })
            {
                await Task.Delay(TimeSpan.FromSeconds(wait));
                if (active.ContainsKey(d.Instance) || !settings.LastDevices.Contains(d.Instance))
                {
                    return; // connected by hand meanwhile, or stopped by the user
                }
                var fresh = browser.Devices.FirstOrDefault(x => x.Instance.Equals(d.Instance, StringComparison.OrdinalIgnoreCase)) ?? d;
                await Connect(fresh, interactive: false, quiet: true);
                if (active.ContainsKey(d.Instance))
                {
                    Log.Info($"{d.Name}: снова играет");
                    return;
                }
            }
            Log.Warn($"{d.Name}: переподключиться не удалось");
            Balloon(L.Disconnected(d.Name), "", ToolTipIcon.Warning);
        }
        finally
        {
            resuming.Remove(d.Instance);
            AfterChange();
        }
    }

    private async Task Connect(AirPlayDevice d, bool interactive, bool quiet = false)
    {
        if (connecting.Contains(d.Instance) || active.ContainsKey(d.Instance))
        {
            return;
        }
        connecting.Add(d.Instance);
        RebuildDevices();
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
                    if (!interactive)
                    {
                        Balloon(d.Name, L.NeedsPasswordHint, ToolTipIcon.Warning);
                        return;
                    }
                    using var form = new PasswordForm(d.Name);
                    if (form.ShowDialog() != DialogResult.OK)
                    {
                        return;
                    }
                    password = form.Password;
                    if (form.Remember)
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
                    Log.Error($"{d.Name}: {e.Message}");
                    Balloon(L.ConnectFailed(d.Name), e.Message, ToolTipIcon.Error);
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

    private void OnSessionFailed(RaopSession s, string message) => OnUi(() =>
    {
        if (active.TryGetValue(s.Device.Instance, out var current) && current == s)
        {
            active.Remove(s.Device.Instance);
            streamer.Remove(s);
            Task.Run(s.Dispose);
            Balloon(L.Disconnected(s.Device.Name), message, ToolTipIcon.Warning);
            AfterChange();
        }
    });

    private void AfterChange()
    {
        streamer.StopIfIdle(connecting.Count > 0 || resuming.Count > 0);
        UpdateLocalMute();
        RebuildDevices();
    }

    private void AutoReconnect()
    {
        if (!settings.Reconnect || DateTime.Now - started > TimeSpan.FromMinutes(3))
        {
            return;
        }
        foreach (var d in browser.Devices)
        {
            if (settings.LastDevices.Contains(d.Instance) && autoTried.Add(d.Instance))
            {
                Log.Info($"Автоподключение: {d.Name}");
                _ = Connect(d, interactive: false);
            }
        }
    }

    /// <summary>Mutes the default output device while streaming (and restores it after).</summary>
    private void UpdateLocalMute()
    {
        bool want = settings.MuteLocal && active.Count > 0;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (want && mutedBefore == null)
            {
                mutedBefore = dev.AudioEndpointVolume.Mute;
                dev.AudioEndpointVolume.Mute = true;
            }
            else if (!want && mutedBefore != null)
            {
                dev.AudioEndpointVolume.Mute = mutedBefore.Value;
                mutedBefore = null;
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Звук компьютера: {e.Message}");
        }
    }

    private void StopAll()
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

    private void Balloon(string title, string text, ToolTipIcon icon)
    {
        tray.BalloonTipTitle = title;
        tray.BalloonTipText = string.IsNullOrWhiteSpace(text) ? " " : text;
        tray.BalloonTipIcon = icon;
        tray.ShowBalloonTip(5000);
    }

    private void Exit()
    {
        Log.Info("Выход");
        var sessions = active.Values.ToList();
        active.Clear();
        UpdateLocalMute();
        foreach (var s in sessions)
        {
            streamer.Remove(s);
        }
        Task.WaitAll([.. sessions.Select(s => Task.Run(s.Stop))], 3000);
        tray.Visible = false;
        browser.Dispose();
        streamer.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Dispose();
            menu.Dispose();
            marshal.Dispose();
            idleIcon.Dispose();
            activeIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}
