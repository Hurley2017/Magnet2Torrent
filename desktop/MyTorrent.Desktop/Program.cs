using Avalonia;
using MyTorrent.Desktop.Platform;
using MyTorrent.Services;

namespace MyTorrent.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.StartupArgs = args;

        var appData = SettingsService.ResolvePlatformAppDataDirectory();
        var singleInstance = new SingleInstanceService(appData);
        if (!singleInstance.TryAcquirePrimary())
        {
            var payload = args.FirstOrDefault(a =>
                a.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) ||
                a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) ?? "FOCUS";

            singleInstance.ForwardToPrimaryAsync(payload).GetAwaiter().GetResult();
            singleInstance.Dispose();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                var logPath = Path.Combine(appData, "crash.log");
                File.AppendAllText(logPath, $"[{DateTimeOffset.Now:O}] UnhandledException: {e.ExceptionObject}\n");
            }
            catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                var logPath = Path.Combine(appData, "crash.log");
                File.AppendAllText(logPath, $"[{DateTimeOffset.Now:O}] UnobservedTaskException: {e.Exception}\n");
            }
            catch { }
            e.SetObserved();
        };

        App.SingleInstance = singleInstance;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            singleInstance.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new AvaloniaNativePlatformOptions
            {
                // Avalonia 12 defaults to Metal on macOS; OpenGL enables Avalonia's OpenGlControlBase
                // for zero-copy GPU libmpv rendering inside a single composited window.
                RenderingMode = [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software]
            })
            .LogToTrace();
}
