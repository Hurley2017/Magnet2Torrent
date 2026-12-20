using MyTorrent.Models;
using MyTorrent.Services;

namespace MyTorrent.UI.Services;

public interface IAppPlatformHost
{
    bool IsMacOS { get; }
    bool IsPlayerOpen { get; }
    string ActivePlayerTitle { get; }

    event Action<bool, string>? PlayerStateChanged;

    void RevealInFileManager(string path);
    void OpenUrl(string url);
    Task CopyToClipboardAsync(string text);
    Task<string?> PickFolderAsync(string? initialPath);
    Task<string?> PickTorrentFileAsync();
    Task<string?> PickSubtitleFileAsync();

    void ApplyThemeMode(string themeMode);
    void UpdateAggregateDownloadStatus(AggregateDownloadStats stats);

    void ShowPlayerConnecting(
        string title,
        Func<Task> onStopRequested,
        StreamPlaybackContext? playbackContext = null);
    Task<MediaFileOption?> PickMediaFileInPlayerAsync(string title, IReadOnlyList<MediaFileOption> options, CancellationToken ct);
    void ShowPlayerStream(
        ActiveStreamHandle handle,
        Func<Task> onStopRequested,
        Func<int, Task> onSelectEpisode,
        Func<Task<bool>> onSaveToDownloads,
        StreamPlaybackContext? playbackContext = null,
        Action<double, double>? onPlaybackProgress = null);
    void UpdatePlayerStreamStats(StreamStatsSnapshot stats);
    void FocusPlayerWindow();
    Task ClosePlayerWindowAsync();
}
