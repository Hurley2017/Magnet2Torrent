using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;

namespace MyTorrent.UI.ViewModels;

public sealed record ConfirmDialogRequest(
    string Title,
    string Message,
    string PrimaryLabel,
    Func<Task> OnPrimary,
    string? SecondaryLabel = null,
    Func<Task>? OnSecondary = null,
    string CancelLabel = "Cancel",
    bool PrimaryIsDestructive = false);

public sealed partial class DownloadsViewModel : ObservableObject
{
    private readonly TorrentEngineService _engine;
    private readonly AppSettings _settings;
    private readonly IAppPlatformHost _platformHost;
    private readonly Action<ConfirmDialogRequest> _showConfirmDialog;
    private readonly Func<DownloadItemViewModel, Task> _onPlayDownload;
    private readonly Action<string, string> _showToastInfo;
    private readonly Action<string, string> _showToastError;

    [ObservableProperty] private string _pasteInput = string.Empty;
    [ObservableProperty] private string _aggregateSummary = "No active transfers";
    [ObservableProperty] private string _downloadSpeedText = "↓ 0 B/s";
    [ObservableProperty] private string _uploadSpeedText = "↑ 0 B/s";
    [ObservableProperty] private int _activeCount;
    [ObservableProperty] private bool _hasDownloads;

    public ObservableCollection<DownloadItemViewModel> Downloads => _engine.Downloads;
    public string DownloadDirectory => _settings.DownloadDirectory;
    public bool ShowEmptyState => !HasDownloads;

    public DownloadsViewModel(
        TorrentEngineService engine,
        AppSettings settings,
        IAppPlatformHost platformHost,
        Action<ConfirmDialogRequest> showConfirmDialog,
        Func<DownloadItemViewModel, Task> onPlayDownload,
        Action<string, string> showToastInfo,
        Action<string, string> showToastError)
    {
        _engine = engine;
        _settings = settings;
        _platformHost = platformHost;
        _showConfirmDialog = showConfirmDialog;
        _onPlayDownload = onPlayDownload;
        _showToastInfo = showToastInfo;
        _showToastError = showToastError;

        _engine.Downloads.CollectionChanged += (_, _) =>
        {
            HasDownloads = _engine.Downloads.Count > 0;
            OnPropertyChanged(nameof(ShowEmptyState));
        };
        HasDownloads = _engine.Downloads.Count > 0;
    }

    public void UpdateAggregateStats(AggregateDownloadStats stats)
    {
        ActiveCount = stats.ActiveCount;
        HasDownloads = stats.TotalCount > 0;
        OnPropertyChanged(nameof(ShowEmptyState));
        DownloadSpeedText = $"↓ {TorrentEngineService.HumanizeBytesZeroSafe(stats.TotalDownloadRateBytes)}/s";
        UploadSpeedText = $"↑ {TorrentEngineService.HumanizeBytesZeroSafe(stats.TotalUploadRateBytes)}/s";
        AggregateSummary = stats.TotalCount == 0
            ? "No transfers yet"
            : $"{stats.ActiveCount} active · {stats.TotalCount} total";
    }

    public void RefreshDownloadDirectory() => OnPropertyChanged(nameof(DownloadDirectory));

    [RelayCommand]
    private async Task AddFromInputAsync()
    {
        var input = (PasteInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(input)) return;

        try
        {
            if (input.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                var vm = await _engine.StartDownloadAsync(input, null, _settings.DownloadDirectory);
                PasteInput = string.Empty;
                _showToastInfo("Download Added", vm.Name);
            }
            else if (File.Exists(input) && input.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                var vm = await _engine.StartDownloadFromTorrentFileAsync(input, null, _settings.DownloadDirectory);
                PasteInput = string.Empty;
                _showToastInfo("Torrent Added", vm.Name);
            }
            else
            {
                _showToastError("Invalid Input", "Paste a valid magnet:? URI or drop a .torrent file.");
            }
        }
        catch (Exception ex)
        {
            _showToastError("Could Not Add Torrent", ex.Message);
        }
    }

    [RelayCommand]
    private async Task OpenTorrentFileAsync()
    {
        var path = await _platformHost.PickTorrentFileAsync();
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var vm = await _engine.StartDownloadFromTorrentFileAsync(path, null, _settings.DownloadDirectory);
            _showToastInfo("Torrent Added", vm.Name);
        }
        catch (Exception ex)
        {
            _showToastError("Invalid Torrent File", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenDownloadFolder()
    {
        Directory.CreateDirectory(_settings.DownloadDirectory);
        _platformHost.RevealInFileManager(_settings.DownloadDirectory);
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        await _engine.PauseAllActiveDownloadsAsync();
        _showToastInfo("Downloads Paused", "All active transfers have been paused.");
    }

    [RelayCommand]
    private async Task ResumeAllAsync()
    {
        await _engine.ResumeAllDownloadsAsync();
        _showToastInfo("Downloads Resumed", "Paused transfers have been resumed.");
    }

    [RelayCommand]
    private async Task PlayDownloadAsync(DownloadItemViewModel? item)
    {
        if (item == null) return;
        await _onPlayDownload(item);
    }

    [RelayCommand]
    private async Task TogglePauseAsync(DownloadItemViewModel? item)
    {
        if (item == null) return;
        try
        {
            if (item.IsPaused)
                await _engine.ResumeDownloadAsync(item.Id);
            else
                await _engine.PauseDownloadAsync(item.Id);
        }
        catch (Exception ex)
        {
            _showToastError("Transfer Error", ex.Message);
        }
    }

    [RelayCommand]
    private void RevealDownload(DownloadItemViewModel? item)
    {
        if (item == null) return;
        var path = _engine.GetPrimaryDownloadedPath(item.Id) ?? item.SaveDirectory;
        _platformHost.RevealInFileManager(path);
    }

    [RelayCommand]
    private void RemoveDownload(DownloadItemViewModel? item)
    {
        if (item == null) return;

        _showConfirmDialog(new ConfirmDialogRequest(
            Title: "Remove Download?",
            Message: $"Choose how you want to remove \"{item.Name}\".",
            PrimaryLabel: "Remove & Delete Files",
            OnPrimary: async () =>
            {
                await _engine.RemoveDownloadAsync(item.Id, deleteData: true);
                _showToastInfo("Download Removed", $"Deleted files for {item.Name}");
            },
            SecondaryLabel: "Keep Files",
            OnSecondary: async () =>
            {
                await _engine.RemoveDownloadAsync(item.Id, deleteData: false);
                _showToastInfo("Download Removed", $"Removed {item.Name} from list (files kept)");
            },
            CancelLabel: "Cancel",
            PrimaryIsDestructive: true));
    }

    public async Task HandleDroppedPayloadsAsync(IEnumerable<string> filePaths, string? text)
    {
        var handled = false;
        foreach (var p in filePaths)
        {
            if (p.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
            {
                try
                {
                    var vm = await _engine.StartDownloadFromTorrentFileAsync(p, null, _settings.DownloadDirectory);
                    _showToastInfo("Torrent Added", vm.Name);
                    handled = true;
                }
                catch (Exception ex)
                {
                    _showToastError("Torrent Load Failed", ex.Message);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(text) && text.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var vm = await _engine.StartDownloadAsync(text.Trim(), null, _settings.DownloadDirectory);
                _showToastInfo("Download Added", vm.Name);
                handled = true;
            }
            catch (Exception ex)
            {
                _showToastError("Magnet Error", ex.Message);
            }
        }

        if (!handled)
            _showToastError("Unsupported Drop", "Drop a .torrent file or magnet:? URI.");
    }
}
