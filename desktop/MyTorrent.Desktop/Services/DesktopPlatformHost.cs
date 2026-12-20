using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using MyTorrent.Desktop.Platform;
using MyTorrent.Desktop.Views;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;

namespace MyTorrent.Desktop.Services;

public sealed class DesktopPlatformHost : IAppPlatformHost
{
    private readonly IPlatformIntegration _platform;
    private readonly AppSettings _settings;
    private readonly TorrentEngineService _engine;
    private readonly Func<Window?> _getMainWindow;
    private readonly Action<AggregateDownloadStats>? _onTrayStatsUpdated;

    private PlayerWindow? _playerWindow;

    public bool IsMacOS => OperatingSystem.IsMacOS();
    public bool IsPlayerOpen => _playerWindow is { IsVisible: true };
    public string ActivePlayerTitle => _playerWindow?.ViewModel.Title ?? string.Empty;

    public event Action<bool, string>? PlayerStateChanged;

    public DesktopPlatformHost(
        IPlatformIntegration platform,
        AppSettings settings,
        TorrentEngineService engine,
        Func<Window?> getMainWindow,
        Action<AggregateDownloadStats>? onTrayStatsUpdated = null)
    {
        _platform = platform;
        _settings = settings;
        _engine = engine;
        _getMainWindow = getMainWindow;
        _onTrayStatsUpdated = onTrayStatsUpdated;
    }

    public void RevealInFileManager(string path) => _platform.RevealInFileManager(path);
    public void OpenUrl(string url) => _platform.OpenUrl(url);

    public async Task CopyToClipboardAsync(string text)
    {
        var win = _getMainWindow();
        var clipboard = win?.Clipboard;
        if (clipboard != null)
            await clipboard.SetTextAsync(text);
    }

    public async Task<string?> PickFolderAsync(string? initialPath)
    {
        var win = _getMainWindow();
        if (win == null) return null;

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            startFolder = await win.StorageProvider.TryGetFolderFromPathAsync(initialPath);

        var folders = await win.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose Download Folder",
            AllowMultiple = false,
            SuggestedStartLocation = startFolder
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickTorrentFileAsync()
    {
        var win = _getMainWindow();
        if (win == null) return null;

        var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open .torrent File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("BitTorrent Files") { Patterns = ["*.torrent"] },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickSubtitleFileAsync()
    {
        var win = _getMainWindow();
        if (win == null) return null;

        var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Subtitle File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Subtitle Files") { Patterns = ["*.srt", "*.ass", "*.ssa", "*.vtt", "*.sub"] },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public void ApplyThemeMode(string themeMode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Application.Current == null) return;
            Application.Current.RequestedThemeVariant = themeMode switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        });
    }

    public void UpdateAggregateDownloadStatus(AggregateDownloadStats stats)
    {
        _platform.SetDockOrBadgeCount(stats.ActiveCount);
        _onTrayStatsUpdated?.Invoke(stats);

        var win = _getMainWindow();
        if (win == null) return;

        var state = stats.HasError
            ? TaskbarProgressState.Error
            : stats.ActiveCount > 0
                ? TaskbarProgressState.Normal
                : stats.AllPaused
                    ? TaskbarProgressState.Paused
                    : TaskbarProgressState.None;

        _platform.SetTaskbarProgress(win, state, stats.WeightedProgressPct);
    }

    private PlayerWindow EnsurePlayerWindow()
    {
        if (_playerWindow != null)
            return _playerWindow;

        var pw = new PlayerWindow(_settings, _engine);
        pw.Closed += (_, _) =>
        {
            _playerWindow = null;
            PlayerStateChanged?.Invoke(false, string.Empty);
        };
        _playerWindow = pw;
        return pw;
    }

    public void ShowPlayerConnecting(
        string title,
        Func<Task> onStopRequested,
        StreamPlaybackContext? playbackContext = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var pw = EnsurePlayerWindow();
            pw.ShowConnecting(title, onStopRequested, playbackContext);
            if (!pw.IsVisible) pw.Show();
            pw.Activate();
            PlayerStateChanged?.Invoke(true, title);
        });
    }

    public async Task<MediaFileOption?> PickMediaFileInPlayerAsync(
        string title,
        IReadOnlyList<MediaFileOption> options,
        CancellationToken ct)
    {
        PlayerWindow pw = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var win = EnsurePlayerWindow();
            if (!win.IsVisible) win.Show();
            if (win.WindowState == WindowState.Minimized)
                win.WindowState = WindowState.Normal;
            win.Activate();
            return win;
        });

        return await pw.ViewModel.PickMediaFileAsync(title, options, ct);
    }

    public void ShowPlayerStream(
        ActiveStreamHandle handle,
        Func<Task> onStopRequested,
        Func<int, Task> onSelectEpisode,
        Func<Task<bool>> onSaveToDownloads,
        StreamPlaybackContext? playbackContext = null,
        Action<double, double>? onPlaybackProgress = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var pw = EnsurePlayerWindow();
            pw.PlayStream(
                handle,
                onStopRequested,
                onSelectEpisode,
                onSaveToDownloads,
                playbackContext,
                onPlaybackProgress);
            if (!pw.IsVisible) pw.Show();
            pw.Activate();
            PlayerStateChanged?.Invoke(true, handle.Title);
        });
    }

    public void UpdatePlayerStreamStats(StreamStatsSnapshot stats)
    {
        _playerWindow?.UpdateStreamStats(stats);
    }

    public void FocusPlayerWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_playerWindow == null) return;
            if (_playerWindow.WindowState == WindowState.Minimized)
                _playerWindow.WindowState = WindowState.Normal;
            if (!_playerWindow.IsVisible)
                _playerWindow.Show();
            _playerWindow.Activate();
        });
    }

    public void TriggerPlayerPlayPause() => _playerWindow?.TriggerPlayPause();
    public void TriggerPlayerSeek(long deltaMs) => _playerWindow?.TriggerSeekRelative(deltaMs);
    public void TriggerPlayerFullscreen() => _playerWindow?.TriggerToggleFullscreen();

    public async Task ClosePlayerWindowAsync()
    {
        var pw = _playerWindow;
        if (pw == null) return;
        await pw.CloseAndWaitAsync();
    }
}
