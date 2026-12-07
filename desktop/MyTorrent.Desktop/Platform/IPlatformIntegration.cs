using Avalonia.Controls;

namespace MyTorrent.Desktop.Platform;

public enum TaskbarProgressState
{
    None,
    Indeterminate,
    Normal,
    Paused,
    Error
}

public sealed record NativeMenuActions(
    Action ShowMainWindow,
    Action OpenMagnetDialog,
    Action OpenTorrentFile,
    Action TogglePlayback,
    Action SeekBackward,
    Action SeekForward,
    Action ToggleFullscreen,
    Action ShowPlayer,
    Action PauseOrResumeAll,
    Action OpenSettings,
    Action QuitApp);

public interface IPlatformIntegration
{
    void SetTaskbarProgress(Window window, TaskbarProgressState state, double progressPct);
    void SetDockOrBadgeCount(int activeCount);
    void RevealInFileManager(string fileOrDirectoryPath);
    void OpenUrl(string url);
    void ConfigureWindowBackdrop(Window window);
    void ConfigureNativeMenu(Avalonia.Application app, NativeMenuActions actions);
}
