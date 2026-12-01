using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace All2PlayAudio.Linux;

/// <summary>An application without a main window: only the tray icon (and the password dialog when needed).</summary>
public sealed class App : Application
{
    private LinuxTray? tray;

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            tray = new LinuxTray(this, desktop);
            desktop.Exit += (_, _) => tray.Shutdown();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
