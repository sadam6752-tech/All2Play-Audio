using Avalonia;
using Avalonia.Controls;

namespace All2PlayAudio.Linux;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        using var single = new Mutex(true, "All2PlayAudio.SingleInstance", out bool first);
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
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}
