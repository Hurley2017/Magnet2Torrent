using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace MyTorrent.Desktop.Platform;

public sealed class MacPlatformIntegration : IPlatformIntegration
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjCLib, EntryPoint = "objc_getClass")]
    private static extern IntPtr ObjcGetClass(string name);

    [DllImport(ObjCLib, EntryPoint = "sel_registerName")]
    private static extern IntPtr SelRegisterName(string name);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr ObjcMsgSend(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr ObjcMsgSendStr(IntPtr receiver, IntPtr selector, string arg);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void ObjcMsgSendPtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    public void SetTaskbarProgress(Window window, TaskbarProgressState state, double progressPct)
    {
        // macOS expresses active download status via Dock badge and Menu Bar status item
    }

    public void SetDockOrBadgeCount(int activeCount)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var nsAppCls = ObjcGetClass("NSApplication");
            if (nsAppCls == IntPtr.Zero) return;
            var sharedApp = ObjcMsgSend(nsAppCls, SelRegisterName("sharedApplication"));
            if (sharedApp == IntPtr.Zero) return;
            var dockTile = ObjcMsgSend(sharedApp, SelRegisterName("dockTile"));
            if (dockTile == IntPtr.Zero) return;

            var labelText = activeCount > 0 ? activeCount.ToString() : string.Empty;
            var nsStringCls = ObjcGetClass("NSString");
            var nsLabel = ObjcMsgSendStr(nsStringCls, SelRegisterName("stringWithUTF8String:"), labelText);
            ObjcMsgSendPtr(dockTile, SelRegisterName("setBadgeLabel:"), nsLabel);
        }
        catch
        {
            // Non-fatal if Dock API unavailable in headless/sandbox session
        }
    }

    public void RevealInFileManager(string fileOrDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(fileOrDirectoryPath)) return;
        try
        {
            if (File.Exists(fileOrDirectoryPath))
            {
                Process.Start(new ProcessStartInfo("open")
                {
                    ArgumentList = { "-R", fileOrDirectoryPath },
                    UseShellExecute = false
                });
            }
            else if (Directory.Exists(fileOrDirectoryPath))
            {
                Process.Start(new ProcessStartInfo("open")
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
            Process.Start(new ProcessStartInfo("open")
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
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.None
        ];
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = 38;
    }

    public void ConfigureNativeMenu(Application app, NativeMenuActions actions)
    {
        try
        {
            var rootMenu = new NativeMenu();

            // File menu
            var fileMenu = new NativeMenu();
            fileMenu.Add(CreateItem("Open Magnet Link…", new KeyGesture(Key.L, KeyModifiers.Meta), actions.OpenMagnetDialog));
            fileMenu.Add(CreateItem("Open .torrent File…", new KeyGesture(Key.O, KeyModifiers.Meta), actions.OpenTorrentFile));
            fileMenu.Add(new NativeMenuItemSeparator());
            fileMenu.Add(CreateItem("Settings…", new KeyGesture(Key.OemComma, KeyModifiers.Meta), actions.OpenSettings));
            rootMenu.Add(new NativeMenuItem("File") { Menu = fileMenu });

            // Playback menu
            var playbackMenu = new NativeMenu();
            playbackMenu.Add(CreateItem("Play / Pause", new KeyGesture(Key.P, KeyModifiers.Meta), actions.TogglePlayback));
            playbackMenu.Add(CreateItem("Seek Back 10s", new KeyGesture(Key.Left, KeyModifiers.Meta), actions.SeekBackward));
            playbackMenu.Add(CreateItem("Seek Forward 10s", new KeyGesture(Key.Right, KeyModifiers.Meta), actions.SeekForward));
            playbackMenu.Add(new NativeMenuItemSeparator());
            playbackMenu.Add(CreateItem("Toggle Fullscreen", new KeyGesture(Key.F, KeyModifiers.Meta | KeyModifiers.Control), actions.ToggleFullscreen));
            rootMenu.Add(new NativeMenuItem("Playback") { Menu = playbackMenu });

            // Window menu
            var windowMenu = new NativeMenu();
            windowMenu.Add(CreateItem("Show MyTorrent", new KeyGesture(Key.D1, KeyModifiers.Meta), actions.ShowMainWindow));
            windowMenu.Add(CreateItem("Show Video Player", new KeyGesture(Key.D2, KeyModifiers.Meta), actions.ShowPlayer));
            windowMenu.Add(new NativeMenuItemSeparator());
            windowMenu.Add(CreateItem("Pause / Resume All Downloads", null, actions.PauseOrResumeAll));
            rootMenu.Add(new NativeMenuItem("Window") { Menu = windowMenu });

            NativeMenu.SetMenu(app, rootMenu);
        }
        catch
        {
            // Ignore if native menu bar unsupported
        }
    }

    private static NativeMenuItem CreateItem(string header, KeyGesture? gesture, Action callback)
    {
        var item = new NativeMenuItem(header) { Gesture = gesture };
        item.Click += (_, _) => callback();
        return item;
    }
}
