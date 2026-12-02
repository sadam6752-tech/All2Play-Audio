using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace All2PlayAudio.Linux;

internal static class Program
{
    /// <summary>Set when the program file was replaced by an update: start the new one after this one ended.</summary>
    public static bool RestartAfterExit { get; set; }

    [STAThread]
    private static int Main(string[] args)
    {
        var single = new Mutex(true, "All2PlayAudio.SingleInstance", out bool first);
        if (!first)
        {
            L.Set(Settings.Load().Language);
            Console.Error.WriteLine(L.AlreadyRunning);
            LinuxTray.Notify(StreamController.AppTitle, L.AlreadyRunning);
            return 0;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            // cancelled background loops (a session that was stopped) are normal
            if (e.Exception.InnerExceptions.Any(x => x is not OperationCanceledException and not ObjectDisposedException))
            {
                Log.Warn($"Task: {e.Exception.GetBaseException().Message}");
            }
            e.SetObserved();
        };
        int code = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

        // free the single instance lock first, or the new copy would think it is already running
        single.ReleaseMutex();
        single.Dispose();
        if (RestartAfterExit && Environment.ProcessPath is { } path && File.Exists(path))
        {
            Log.Info("Запуск новой версии");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = false })?.Dispose();
        }
        return code;
    }

    /// <summary>
    /// The file of this running program was replaced (apt upgrade, install.sh): Linux keeps running the old one, whose
    /// file is then shown as "(deleted)".
    /// </summary>
    public static bool ProgramFileReplaced()
    {
        try
        {
            var target = new FileInfo("/proc/self/exe").LinkTarget;
            return target != null && target.EndsWith(" (deleted)") && Environment.ProcessPath is { } path && File.Exists(path);
        }
        catch
        {
            return false;
        }
    }
}
