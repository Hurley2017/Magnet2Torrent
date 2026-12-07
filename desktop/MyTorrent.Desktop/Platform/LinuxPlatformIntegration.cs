using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace MyTorrent.Desktop.Platform;

public sealed class LinuxPlatformIntegration : IPlatformIntegration
{
    public void SetTaskbarProgress(Window window, TaskbarProgressState state, double progressPct)
    {
        // Linux desktop environments use AppIndicator/StatusNotifier tray tooltip
    }

    public void SetDockOrBadgeCount(int activeCount)
    {
    }

    public void RevealInFileManager(string fileOrDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(fileOrDirectoryPath)) return;
        try
        {
            var targetDir = File.Exists(fileOrDirectoryPath)
                ? Path.GetDirectoryName(fileOrDirectoryPath) ?? fileOrDirectoryPath
                : fileOrDirectoryPath;
            if (!Directory.Exists(targetDir)) return;

            Process.Start(new ProcessStartInfo("xdg-open")
            {
                ArgumentList = { targetDir },
                UseShellExecute = false
            });
        }
        catch { }
    }

    public void OpenUrl(string url)
    {
        if (!UrlGuard.TryGetSafeHttpUrl(url, out var safeUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open")
            {
                ArgumentList = { safeUrl },
                UseShellExecute = false
            });
        }
        catch { }
    }

    public void ConfigureWindowBackdrop(Window window)
    {
        window.TransparencyLevelHint =
        [
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.None
        ];
    }

    public void ConfigureNativeMenu(Application app, NativeMenuActions actions)
    {
    }
}
