using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;

namespace MyTorrent.Desktop.Platform;

public sealed class WindowsPlatformIntegration : IPlatformIntegration
{
    private enum TbpFlag : uint
    {
        NoProgress = 0x0,
        Indeterminate = 0x1,
        Normal = 0x2,
        Error = 0x4,
        Paused = 0x8
    }

    [ComImport]
    [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);
        void SetProgressValue(IntPtr hwnd, ulong ullCompleted, ulong ullTotal);
        void SetProgressState(IntPtr hwnd, TbpFlag tbpFlags);
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    [ClassInterface(ClassInterfaceType.None)]
    private class TaskbarListComObject { }

    private ITaskbarList3? _taskbar;
    private bool _taskbarInitAttempted;

    private ITaskbarList3? GetTaskbar()
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (_taskbarInitAttempted) return _taskbar;
        _taskbarInitAttempted = true;
        try
        {
            _taskbar = (ITaskbarList3)new TaskbarListComObject();
            _taskbar.HrInit();
        }
        catch
        {
            _taskbar = null;
        }
        return _taskbar;
    }

    public void SetTaskbarProgress(Window window, TaskbarProgressState state, double progressPct)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var tb = GetTaskbar();
            var hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (tb == null || hwnd == IntPtr.Zero) return;

            var flag = state switch
            {
                TaskbarProgressState.Normal => TbpFlag.Normal,
                TaskbarProgressState.Paused => TbpFlag.Paused,
                TaskbarProgressState.Error => TbpFlag.Error,
                TaskbarProgressState.Indeterminate => TbpFlag.Indeterminate,
                _ => TbpFlag.NoProgress
            };

            tb.SetProgressState(hwnd, flag);
            if (state is TaskbarProgressState.Normal or TaskbarProgressState.Paused or TaskbarProgressState.Error)
            {
                var clamped = (ulong)Math.Clamp(Math.Round(progressPct * 10), 0, 1000);
                tb.SetProgressValue(hwnd, clamped, 1000);
            }
        }
        catch
        {
            // Non-fatal COM interop safeguard
        }
    }

    public void SetDockOrBadgeCount(int activeCount)
    {
        // Windows uses taskbar progress bar & tray icon tooltip
    }

    public void RevealInFileManager(string fileOrDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(fileOrDirectoryPath)) return;
        try
        {
            if (File.Exists(fileOrDirectoryPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    ArgumentList = { "/select," + fileOrDirectoryPath },
                    UseShellExecute = false
                });
            }
            else if (Directory.Exists(fileOrDirectoryPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    ArgumentList = { fileOrDirectoryPath },
                    UseShellExecute = false
                });
            }
        }
        catch { }
    }

    public void OpenUrl(string url)
    {
        if (!UrlGuard.TryGetSafeHttpUrl(url, out var safeUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
        }
        catch { }
    }

    public void ConfigureWindowBackdrop(Window window)
    {
        window.TransparencyLevelHint =
        [
            WindowTransparencyLevel.Mica,
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.None
        ];
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = 38;
        // Comply with Windows 10/11 standard chrome: Minimize, Maximize/Restore (Snap Layouts), Close only
        // (no macOS-style FullScreen caption button and no duplicate window Title overlay over the sidebar logo).
        WindowDrawnDecorations.SetTitleBarDecorations(
            window,
            TitleBarDecorations.MinimizeButton |
            TitleBarDecorations.MaximizeButton |
            TitleBarDecorations.CloseButton);
    }

    public void ConfigureNativeMenu(Application app, NativeMenuActions actions)
    {
        // Windows uses in-window chrome & TrayIcon menu
    }
}
