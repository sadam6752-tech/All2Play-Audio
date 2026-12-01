using All2PlayAudio.Ui;

namespace All2PlayAudio;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].StartsWith("--"))
        {
            Log.Init("log-test.txt");
            return TestMode.Run(args);
        }
        using var single = new Mutex(true, @"Local\All2PlayAudio.SingleInstance", out bool first);
        if (!first)
        {
            L.Set(Settings.Load().Language);
            MessageBox.Show(L.AlreadyRunning, "AirPlay",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error($"UI: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"Unhandled: {e.ExceptionObject}");
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }
}
