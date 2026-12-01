using System.Diagnostics;
using System.Reflection;
using All2PlayAudio.Audio;
using All2PlayAudio.Discovery;
using NAudio.CoreAudioApi;

namespace All2PlayAudio.Ui;

/// <summary>
/// The Windows tray icon with its menu: AirPlay devices of the network, volume, sound source and options. Devices and
/// connections are handled by <see cref="StreamController"/>.
/// </summary>
public sealed class TrayApp : ApplicationContext
{
    private static readonly Color IdleColor = Color.FromArgb(120, 120, 120);
    private static readonly Color ActiveColor = Color.FromArgb(0, 122, 255);

    private readonly Settings settings = Settings.Load();
    private readonly Control marshal = new();
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly SwitchableSource source = new(new LoopbackSource(), new AppsSource());
    private readonly StreamController controller;
    private readonly Icon idleIcon = TrayIcons.Create(IdleColor);
    private readonly Icon activeIcon = TrayIcons.Create(ActiveColor);
    private readonly ToolStripSeparator devicesEnd = new();
    private readonly TrackBar volumeBar;
    private readonly ToolStripLabel volumeLabel = new();
    private readonly System.Windows.Forms.Timer volumeDebounce = new() { Interval = 250 };
    private bool? mutedBefore;

    private static string AppTitle => StreamController.AppTitle;
    private static string AppVersion => StreamController.AppVersion;

    public TrayApp()
    {
        Log.Verbose = settings.VerboseLog;
        L.Set(settings.Language);
        Log.Info($"{AppTitle} {AppVersion} запущен");
        _ = marshal.Handle; // a real window, so BeginInvoke reaches the UI thread (CreateControl does nothing for a hidden control)
        controller = new StreamController(settings, source, OnUi)
        {
            Notify = (title, text, error) => Balloon(title, text, error ? ToolTipIcon.Error : ToolTipIcon.Warning),
            AskPassword = AskPassword,
        };
        controller.Changed += () =>
        {
            RebuildDevices();
            UpdateLocalMute();
        };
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
            controller.SetVolume(settings.Volume);
        };
        UpdateVolumeLabel();

        BuildMenu();
        menu.Opening += (_, _) =>
        {
            controller.Browser.Refresh();
            RebuildDevices();
        };

        tray = new NotifyIcon
        {
            Icon = idleIcon,
            Text = controller.Tooltip,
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

        controller.Start();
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

    private Task<(string Password, bool Remember)?> AskPassword(string deviceName)
    {
        using var form = new PasswordForm(deviceName);
        (string, bool)? answer = form.ShowDialog() == DialogResult.OK ? (form.Password, form.Remember) : null;
        return Task.FromResult(answer);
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
        menu.Items.Add(L.StopAll, null, (_, _) => controller.StopAll());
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
        if (controller == null)
        {
            return; // menu built before the controller exists
        }
        int end = menu.Items.IndexOf(devicesEnd);
        for (int i = end - 1; i >= 1; i--)
        {
            menu.Items.RemoveAt(i);
        }
        var devices = controller.Devices;
        int insert = 1;
        if (devices.Count == 0)
        {
            menu.Items.Insert(insert, new ToolStripMenuItem(L.Searching) { Enabled = false });
        }
        foreach (var d in devices)
        {
            bool busy = controller.IsConnecting(d.Instance);
            var item = new ToolStripMenuItem(busy ? $"{d.Name}  ({L.Connecting})" : d.Name)
            {
                Checked = controller.IsActive(d.Instance),
                Enabled = !busy,
                ToolTipText = $"{d.Address}:{d.Port}  {d.Model}",
            };
            var device = d;
            item.Click += (_, _) => controller.Toggle(device);
            menu.Items.Insert(insert++, item);
        }
        // devices that stream but dropped out of discovery
        foreach (var d in controller.ActiveDevices.Where(a => devices.All(d => !d.Instance.Equals(a.Instance, StringComparison.OrdinalIgnoreCase))))
        {
            var device = d;
            var item = new ToolStripMenuItem(d.Name) { Checked = true };
            item.Click += (_, _) => controller.Toggle(device);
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
        tray.Icon = controller.IsStreaming ? activeIcon : idleIcon;
        var text = controller.Tooltip;
        tray.Text = text.Length > 127 ? text[..127] : text;
    }

    /// <summary>Mutes the default output device while streaming (and restores it after).</summary>
    private void UpdateLocalMute()
    {
        bool want = settings.MuteLocal && controller.IsStreaming;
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
        controller.Dispose();
        UpdateLocalMute();
        tray.Visible = false;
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
