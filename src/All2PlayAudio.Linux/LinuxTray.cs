using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace All2PlayAudio.Linux;

/// <summary>
/// The tray icon of the Linux version (StatusNotifierItem, shown by Cinnamon, KDE, XFCE; GNOME needs the
/// AppIndicator extension) with its menu: devices, volume, sound source, options.
/// </summary>
public sealed class LinuxTray
{
    private static readonly Color IdleColor = Color.FromRgb(120, 120, 120);
    private static readonly Color ActiveColor = Color.FromRgb(0, 122, 255);

    private readonly IClassicDesktopStyleApplicationLifetime desktop;
    private readonly Settings settings = Settings.Load();
    private readonly PulseSource source;
    private readonly StreamController controller;
    private readonly TrayIcon? tray;
    private readonly NativeMenu rootMenu = new();
    private readonly WindowIcon idleIcon = MakeIcon(IdleColor);
    private readonly WindowIcon activeIcon = MakeIcon(ActiveColor);
    private readonly object pulseSync = new();
    private string? defaultBefore;
    private bool shutDown;

    // selected programs: moved to "All2Play" while streaming (ids of the streams we moved, to put them back)
    private readonly HashSet<int> moved = [];
    private System.Threading.Timer? routeTimer;
    private readonly CancellationTokenSource subscription = new();
    private volatile bool routeActive;
    private volatile string[] routeApps = [];
    private volatile List<Pulse.Stream> streams = [];

    public LinuxTray(Application app, IClassicDesktopStyleApplicationLifetime desktop)
    {
        this.desktop = desktop;
        Log.Verbose = settings.VerboseLog;
        L.Set(settings.Language);
        Log.Info($"{StreamController.AppTitle} {StreamController.AppVersion} запущен (Linux)");

        source = new PulseSource(() => settings.SourceMode == "apps" ? Pulse.SinkMonitor : "@DEFAULT_MONITOR@");
        controller = new StreamController(settings, source, a => Dispatcher.UIThread.Post(a))
        {
            Notify = (title, text, _) => Notify(title, text),
            AskPassword = PasswordWindow.Ask,
        };
        controller.Changed += () =>
        {
            BuildMenu();
            UpdateLocalMute();
            UpdateRouting();
        };

        // the whole menu (with all submenus) exists before the icon is handed to the panel: submenus added after
        // that were shown empty (a thin bar) by the panel the first time
        BuildMenu();
        rootMenu.NeedsUpdate += (_, _) =>
        {
            controller.Browser.Refresh();
            Task.Run(ApplyRouting); // also refreshes the list of playing programs
        };
        tray = new TrayIcon
        {
            Icon = idleIcon,
            ToolTipText = controller.Tooltip,
            Menu = rootMenu,
            IsVisible = true,
        };
        tray.Clicked += (_, _) => ShowVolume(); // left click: the volume slider (right click: the menu)
        TrayIcon.SetIcons(app, [tray]);

        Task.Run(() =>
        {
            if (!Pulse.Available(out var problem))
            {
                Log.Error(L.MissingTools(problem));
                Notify(StreamController.AppTitle, L.MissingTools(problem));
                return;
            }
            Pulse.EnsureSink();
        });
        UpdateRouting();
        routeTimer = new System.Threading.Timer(_ => ApplyRouting(), null, 3000, 3000);
        Pulse.Subscribe(() => Task.Run(ApplyRouting), subscription.Token);
        // an update replaced the program file: end and start the new version (it reconnects the last devices)
        updateWatch = new System.Threading.Timer(_ =>
        {
            if (Program.ProgramFileReplaced())
            {
                updateWatch?.Dispose();
                Dispatcher.UIThread.Post(() =>
                {
                    Log.Info("Программа обновлена — перезапуск");
                    Program.RestartAfterExit = true;
                    Exit();
                });
            }
        }, null, 10_000, 10_000);
        controller.Start();
    }

    private System.Threading.Timer? updateWatch;

    /// <summary>What the routing timer works with (read off the UI thread).</summary>
    private void UpdateRouting()
    {
        routeApps = [.. settings.SourceApps];
        routeActive = settings.SourceMode == "apps" && controller.IsStreaming && !shutDown;
        Task.Run(ApplyRouting);
    }

    /// <summary>
    /// Every 3 s: the streams of the selected programs go to "All2Play" while streaming in the "apps" mode, and come
    /// back to the default output afterwards (only those this program moved; ones moved by hand stay).
    /// </summary>
    private void ApplyRouting()
    {
        lock (pulseSync)
        {
            var now = Pulse.Streams();
            bool listChanged = !now.Select(s => s.Binary).ToHashSet().SetEquals(streams.Select(s => s.Binary));
            streams = now;
            if (listChanged)
            {
                Dispatcher.UIThread.Post(BuildMenu);
            }
            var sink = Pulse.SinkIndex(Pulse.SinkName);
            if (sink == null)
            {
                return;
            }
            var apps = new HashSet<string>(routeApps, StringComparer.OrdinalIgnoreCase);
            foreach (var s in now)
            {
                bool want = routeActive && apps.Contains(s.Binary);
                if (want && s.Sink != sink)
                {
                    Pulse.MoveStream(s.Id, Pulse.SinkName);
                    moved.Add(s.Id);
                    Log.Info($"Программа «{s.Title}» ({s.Binary}) → All2Play");
                }
                else if (!want && moved.Contains(s.Id))
                {
                    Pulse.MoveStream(s.Id, defaultBefore ?? "@DEFAULT_SINK@");
                    moved.Remove(s.Id);
                    Log.Info($"Программа «{s.Title}» ({s.Binary}) снова на выходе по умолчанию");
                }
            }
            moved.IntersectWith(now.Select(s => s.Id));
        }
    }

    private void ToggleApp(string binary)
    {
        if (settings.SourceApps.RemoveAll(x => x.Equals(binary, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            settings.SourceApps.Add(binary);
            settings.SourceMode = "apps"; // choosing a program means: only the programs
        }
        settings.Save();
        Log.Info($"Программы для AirPlay: {string.Join(", ", settings.SourceApps)}");
        UpdateLocalMute();
        UpdateRouting();
        BuildMenu();
    }

    /// <summary>A desktop notification (notify-send, part of every Mint / Ubuntu desktop).</summary>
    public static void Notify(string title, string text)
    {
        try
        {
            var psi = new ProcessStartInfo("notify-send") { UseShellExecute = false };
            psi.ArgumentList.Add("--app-name=All2Play Audio");
            psi.ArgumentList.Add(title);
            if (!string.IsNullOrWhiteSpace(text))
            {
                psi.ArgumentList.Add(text);
            }
            Process.Start(psi)?.Dispose();
        }
        catch
        {
            // no notification daemon
        }
    }

    private static void Open(params string[][] commands)
    {
        foreach (var c in commands)
        {
            try
            {
                var psi = new ProcessStartInfo(c[0]) { UseShellExecute = false };
                foreach (var a in c.Skip(1))
                {
                    psi.ArgumentList.Add(a);
                }
                Process.Start(psi)?.Dispose();
                return;
            }
            catch
            {
                // not installed, try the next one
            }
        }
    }

    // ------------------------------------------------------------------ menu

    private static NativeMenuItem Item(string header, Action? click = null, bool? check = null, bool radio = false, bool enabled = true)
    {
        var item = new NativeMenuItem(header) { IsEnabled = enabled };
        if (check != null)
        {
            item.ToggleType = radio ? NativeMenuItemToggleType.Radio : NativeMenuItemToggleType.CheckBox;
            item.IsChecked = check.Value;
        }
        if (click != null)
        {
            item.Click += (_, _) => click();
        }
        return item;
    }

    // The menu is built once and then changed in place: the submenus stay the same objects and get new items only
    // when their content changed. Rebuilding everything made an opening submenu show up empty (a thin bar), because
    // the panel was still showing the replaced one.
    private readonly NativeMenuItem devicesHeader = new() { IsEnabled = false };
    private readonly NativeMenuItemSeparator devicesEnd = new();
    private readonly NativeMenu volumeMenu = new();
    private readonly NativeMenu sourceMenu = new();
    private readonly NativeMenu settingsMenu = new();
    private readonly NativeMenu languageMenu = new();
    private NativeMenuItem? volumeItem, sourceItem, settingsItem, languageItem, stopItem, exitItem, versionItem;
    private string devicesShown = "", volumeShown = "", sourceShown = "", settingsShown = "", languageShown = "";

    /// <summary>Replaces the items of a menu, but only when their description (<paramref name="state"/>) changed.</summary>
    private static void Fill(NativeMenu menu, ref string shown, string state, Func<IEnumerable<NativeMenuItemBase>> items)
    {
        if (state == shown)
        {
            return;
        }
        shown = state;
        menu.Items.Clear();
        foreach (var i in items())
        {
            menu.Add(i);
        }
    }

    private void BuildMenu()
    {
        if (shutDown)
        {
            return;
        }
        var menu = rootMenu;
        if (volumeItem == null)
        {
            volumeItem = new NativeMenuItem { Menu = volumeMenu };
            sourceItem = new NativeMenuItem { Menu = sourceMenu };
            settingsItem = new NativeMenuItem { Menu = settingsMenu };
            languageItem = new NativeMenuItem { Menu = languageMenu };
            stopItem = new NativeMenuItem();
            stopItem.Click += (_, _) => controller.StopAll();
            exitItem = new NativeMenuItem();
            exitItem.Click += (_, _) => Exit();
            versionItem = new NativeMenuItem { IsEnabled = false };
            foreach (var i in new NativeMenuItemBase[]
                { devicesHeader, devicesEnd, volumeItem, sourceItem, settingsItem, stopItem, exitItem, new NativeMenuItemSeparator(), versionItem })
            {
                menu.Add(i);
            }
        }
        // texts of the fixed items (they change with the language)
        devicesHeader.Header = L.Devices;
        volumeItem.Header = settings.Volume == 0 ? L.VolumeOff : L.Volume(settings.Volume);
        sourceItem!.Header = L.SoundSource;
        settingsItem!.Header = L.Settings;
        languageItem!.Header = L.Language;
        stopItem!.Header = L.StopAll;
        exitItem!.Header = L.Exit;
        versionItem!.Header = $"{StreamController.AppTitle} · {L.Version(StreamController.AppVersion)}";

        // devices: between the header and the separator
        var devices = controller.Devices;
        var lost = controller.ActiveDevices
            .Where(a => devices.All(x => !x.Instance.Equals(a.Instance, StringComparison.OrdinalIgnoreCase))).ToList();
        string devicesState = L.Lang + "|" + string.Join("|", devices.Concat(lost).Select(d =>
            $"{d.Instance}:{controller.IsActive(d.Instance)}:{controller.IsConnecting(d.Instance)}"));
        if (devicesState != devicesShown)
        {
            devicesShown = devicesState;
            int start = menu.Items.IndexOf(devicesHeader) + 1;
            while (menu.Items[start] != devicesEnd)
            {
                menu.Items.RemoveAt(start);
            }
            var items = new List<NativeMenuItemBase>();
            if (devices.Count == 0 && lost.Count == 0)
            {
                items.Add(Item(L.Searching, enabled: false));
            }
            foreach (var d in devices)
            {
                var device = d;
                bool busy = controller.IsConnecting(d.Instance);
                items.Add(Item(busy ? $"{d.Name}  ({L.Connecting})" : d.Name, () => controller.Toggle(device),
                    check: controller.IsActive(d.Instance), enabled: !busy));
            }
            foreach (var d in lost)
            {
                var device = d;
                items.Add(Item(d.Name, () => controller.Toggle(device), check: true));
            }
            for (int i = 0; i < items.Count; i++)
            {
                menu.Items.Insert(start + i, items[i]);
            }
        }

        // volume: a slider in a small window (a Linux tray menu cannot hold one), or steps of 10 %
        Fill(volumeMenu, ref volumeShown, $"{L.Lang}|{settings.Volume}", () =>
        {
            var volume = new List<NativeMenuItemBase> { Item(L.VolumeSlider, ShowVolume), new NativeMenuItemSeparator() };
            for (int v = 100; v >= 0; v -= 10)
            {
                int value = v;
                volume.Add(Item(v == 0 ? L.VolumeOff : $"{v} %", () => SetVolume(value), check: settings.Volume == v, radio: true));
            }
            return volume;
        });

        // sound source: the mode, then the programs that play now and the ones chosen before
        bool sinkMode = settings.SourceMode == "apps";
        var playing = streams;
        var names = playing.Select(s => s.Binary)
            .Concat(settings.SourceApps)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        string Title(string name) =>
            playing.FirstOrDefault(s => s.Binary.Equals(name, StringComparison.OrdinalIgnoreCase)).Title ?? name;
        string sourceState = $"{L.Lang}|{sinkMode}|" + string.Join("|", names.Select(n =>
            $"{n}:{Title(n)}:{settings.SourceApps.Contains(n, StringComparer.OrdinalIgnoreCase)}"));
        Fill(sourceMenu, ref sourceShown, sourceState, () =>
        {
            var items = new List<NativeMenuItemBase>
            {
                Item(L.AllSound, () => SetSourceMode("all"), check: !sinkMode, radio: true),
                Item(L.SinkOnly, () => SetSourceMode("apps"), check: sinkMode, radio: true),
                new NativeMenuItemSeparator(),
                Item(L.AppsHeader, enabled: false),
            };
            if (names.Count == 0)
            {
                items.Add(Item(L.NoApps, enabled: false));
            }
            foreach (var name in names)
            {
                var title = Title(name);
                var binary = name;
                items.Add(Item(title.Equals(name, StringComparison.OrdinalIgnoreCase) ? name : $"{title}  ({name})",
                    () => ToggleApp(binary), check: settings.SourceApps.Contains(name, StringComparer.OrdinalIgnoreCase)));
            }
            items.Add(new NativeMenuItemSeparator());
            items.Add(Item(L.SinkHint, enabled: false));
            items.Add(Item(L.OpenSoundSettings, () => Open(["pavucontrol"], ["cinnamon-settings", "sound"], ["gnome-control-center", "sound"])));
            return items;
        });

        Fill(languageMenu, ref languageShown, $"{L.Lang}|{settings.Language}", () =>
            L.Languages.Select(code => (NativeMenuItemBase)Item(L.LanguageName(code), () =>
            {
                settings.Language = code;
                settings.Save();
                L.Set(code);
                BuildMenu();
            }, check: settings.Language == code, radio: true)).ToList());

        bool autostart = false;
        try
        {
            autostart = Settings.Autostart;
        }
        catch
        {
            // not readable
        }
        string settingsState = $"{L.Lang}|{settings.MuteLocal}|{settings.Reconnect}|{settings.AutoResume}|{autostart}|{settings.VerboseLog}";
        Fill(settingsMenu, ref settingsShown, settingsState, () =>
        [
            Item(L.MuteLocal, () => Toggle(() => settings.MuteLocal = !settings.MuteLocal, UpdateLocalMute), check: settings.MuteLocal),
            Item(L.Reconnect, () => Toggle(() => settings.Reconnect = !settings.Reconnect), check: settings.Reconnect),
            Item(L.AutoResume, () => Toggle(() => settings.AutoResume = !settings.AutoResume), check: settings.AutoResume),
            Item(L.Autostart, () =>
            {
                try
                {
                    Settings.Autostart = !autostart;
                }
                catch (Exception e)
                {
                    Notify(L.AutostartTitle, e.Message);
                }
                BuildMenu();
            }, check: autostart),
            Item(L.VerboseLog, () => Toggle(() => settings.VerboseLog = Log.Verbose = !settings.VerboseLog), check: settings.VerboseLog),
            languageItem,
            Item(L.OpenLog, () => Open(["xdg-open", Log.FilePath])),
            Item(L.ForgetPasswords, () =>
            {
                settings.Passwords.Clear();
                settings.Save();
            }),
        ]);

        if (tray != null)
        {
            tray.Icon = controller.IsStreaming ? activeIcon : idleIcon;
            tray.ToolTipText = controller.Tooltip;
        }
    }

    private void Toggle(Action change, Action? after = null)
    {
        change();
        settings.Save();
        after?.Invoke();
        BuildMenu();
    }

    private void ShowVolume() => VolumeWindow.Show(settings.Volume, SetVolume);

    private void SetVolume(int v)
    {
        controller.SetVolume(v);
        BuildMenu();
    }

    private void SetSourceMode(string mode)
    {
        settings.SourceMode = mode;
        settings.Save();
        Log.Info($"Источник: {(mode == "apps" ? "выход All2Play" : "весь звук")}");
        UpdateLocalMute(); // the parec watcher follows within 2 s
        UpdateRouting();
        BuildMenu();
    }

    /// <summary>
    /// "Mute this PC" with all sound: while streaming, "All2Play" becomes the default output and the playing programs
    /// move there (it has no speakers); afterwards the previous output comes back.
    /// </summary>
    private void UpdateLocalMute()
    {
        bool want = settings.MuteLocal && controller.IsStreaming && settings.SourceMode != "apps" && !shutDown;
        Task.Run(() =>
        {
            lock (pulseSync)
            {
                if (want && defaultBefore == null)
                {
                    var current = Pulse.DefaultSink();
                    if (current == null || current == Pulse.SinkName)
                    {
                        return;
                    }
                    defaultBefore = current;
                    Pulse.SetDefaultSink(Pulse.SinkName);
                    Pulse.MoveAllStreams(Pulse.SinkName);
                    Log.Info($"Звук компьютера выключен: выход по умолчанию «All2Play» (был «{current}»)");
                }
                else if (!want && defaultBefore != null)
                {
                    Pulse.SetDefaultSink(defaultBefore);
                    Pulse.MoveAllStreams(defaultBefore);
                    Log.Info($"Звук компьютера снова на «{defaultBefore}»");
                    defaultBefore = null;
                }
            }
        });
    }

    private void Exit()
    {
        Log.Info("Выход");
        desktop.Shutdown();
    }

    /// <summary>On exit: sessions down, the previous output back, the virtual output removed.</summary>
    public void Shutdown()
    {
        if (shutDown)
        {
            return;
        }
        shutDown = true;
        if (tray != null)
        {
            tray.IsVisible = false;
        }
        routeTimer?.Dispose();
        updateWatch?.Dispose();
        subscription.Cancel();
        routeActive = false;
        ApplyRouting(); // the selected programs back to the normal output
        controller.Dispose();
        lock (pulseSync)
        {
            if (defaultBefore != null)
            {
                Pulse.SetDefaultSink(defaultBefore);
                Pulse.MoveAllStreams(defaultBefore);
                defaultBefore = null;
            }
            Pulse.RemoveSink();
        }
    }

    // ------------------------------------------------------------------ icon

    /// <summary>
    /// The tray glyph (a speaker with two sound waves, as in tools/make-icon.ps1), drawn at runtime: grey when idle,
    /// blue while streaming.
    /// </summary>
    private static WindowIcon MakeIcon(Color color)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(64, 64), new Vector(96, 96));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            var brush = new SolidColorBrush(color);
            var speaker = new StreamGeometry();
            using (var g = speaker.Open())
            {
                g.BeginFigure(new Point(4, 22), true);
                g.LineTo(new Point(18, 22));
                g.LineTo(new Point(34, 8));
                g.LineTo(new Point(34, 56));
                g.LineTo(new Point(18, 42));
                g.LineTo(new Point(4, 42));
                g.EndFigure(true);
            }
            ctx.DrawGeometry(brush, null, speaker);
            // two waves around (34,32), from -50° to +50°
            var pen = new Pen(brush, 6, lineCap: PenLineCap.Round);
            foreach (double r in new[] { 12.0, 22.0 })
            {
                double a = 50 * Math.PI / 180;
                var wave = new StreamGeometry();
                using (var g = wave.Open())
                {
                    g.BeginFigure(new Point(34 + r * Math.Cos(a), 32 - r * Math.Sin(a)), false);
                    g.ArcTo(new Point(34 + r * Math.Cos(a), 32 + r * Math.Sin(a)), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, wave);
            }
        }
        var stream = new MemoryStream();
        bitmap.Save(stream);
        stream.Position = 0;
        return new WindowIcon(stream);
    }
}
