using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;

namespace MyTorrent.UI.ViewModels;

public sealed class ToastNotificationItem
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string Title { get; init; }
    public required string Message { get; init; }
    public string AccentBorderHex { get; init; } = "#3B3B48";
    public string? ActionLabel { get; init; }
    public Action? OnAction { get; init; }
    public bool HasAction => !string.IsNullOrWhiteSpace(ActionLabel) && OnAction != null;
}

public sealed partial class MainShellViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly ProviderConfigManager _providerConfigManager;
    private readonly SearchService _searchService;
    private readonly TorrentEngineService _engine;
    private readonly IAppPlatformHost _platformHost;
    private readonly LibraryService _libraryService;

    private CancellationTokenSource? _activeStreamStartCts;
    private TaskCompletionSource<MediaFileOption?>? _filePickerTcs;
    private ProviderUpdateInfo? _pendingProviderUpdate;

    public SearchViewModel SearchVm { get; }
    public LibraryViewModel LibraryVm { get; }
    public DownloadsViewModel DownloadsVm { get; }
    public SettingsViewModel SettingsVm { get; }

    public ObservableCollection<ToastNotificationItem> ActiveToasts { get; } = new();

    [ObservableProperty] private bool _isConsentAccepted;
    [ObservableProperty] private string _activeTab = "Search";
    [ObservableProperty] private bool _isSidebarCollapsed;
    [ObservableProperty] private int _activeDownloadCount;
    [ObservableProperty] private string _sidebarSpeedLabel = string.Empty;
    [ObservableProperty] private bool _isPlayerActive;
    [ObservableProperty] private string _nowPlayingTitle = string.Empty;

    // Top OTA Provider Update Banner (user-confirmed download & hot-reload)
    [ObservableProperty] private bool _isProviderUpdateBannerVisible;
    [ObservableProperty] private string _providerUpdateBannerText = string.Empty;
    [ObservableProperty] private string _providerUpdateReleaseNotes = string.Empty;
    [ObservableProperty] private bool _isDownloadingProviderUpdate;

    // Multi-file torrent episode picker overlay (cancellation-safe)
    private List<MediaFileOption> _allFilePickerOptions = new();
    [ObservableProperty] private bool _isFilePickerVisible;
    [ObservableProperty] private string _filePickerTitle = "Choose Media File";
    [ObservableProperty] private string _filePickerSearchQuery = string.Empty;
    [ObservableProperty] private bool _showFilePickerSearch;
    public ObservableCollection<MediaFileOption> FilePickerOptions { get; } = new();

    // Global Drag-and-Drop visual overlay
    [ObservableProperty] private bool _isGlobalDragOver;

    // Quick Open Magnet modal overlay
    [ObservableProperty] private bool _isMagnetModalVisible;
    [ObservableProperty] private string _magnetModalInput = string.Empty;

    // Reliable themed explicit-action Confirm Dialog overlay
    [ObservableProperty] private ConfirmDialogRequest? _activeConfirmDialog;
    public bool IsConfirmDialogVisible => ActiveConfirmDialog != null;
    public bool ConfirmDialogHasSecondary => !string.IsNullOrWhiteSpace(ActiveConfirmDialog?.SecondaryLabel);

    public bool IsSearchTab => ActiveTab == "Search";
    public bool IsLibraryTab => ActiveTab == "Library";
    public bool IsDownloadsTab => ActiveTab == "Downloads";
    public bool IsSettingsTab => ActiveTab == "Settings";
    public bool HasActiveDownloadBadge => ActiveDownloadCount > 0;
    public bool IsMacOS => _platformHost.IsMacOS;
    public Avalonia.Thickness SidebarTopMargin => _platformHost.IsMacOS
        ? new Avalonia.Thickness(10, 42, 10, 12)
        : new Avalonia.Thickness(10, 14, 10, 12);
    public Avalonia.Thickness WorkspaceTopMargin => OperatingSystem.IsWindows()
        ? new Avalonia.Thickness(0, 34, 0, 0)
        : new Avalonia.Thickness(0, 16, 0, 0);
    public double SidebarWidth => IsSidebarCollapsed ? 64 : 228;

    public event Action? FocusSearchRequested;

    public MainShellViewModel(
        SettingsService settingsService,
        AppSettings settings,
        ProviderConfigManager providerConfigManager,
        SearchService searchService,
        TorrentEngineService engine,
        IAppPlatformHost platformHost)
    {
        _settingsService = settingsService;
        _settings = settings;
        _providerConfigManager = providerConfigManager;
        _searchService = searchService;
        _engine = engine;
        _platformHost = platformHost;
        _libraryService = new LibraryService(_settingsService, _settings, _searchService);

        IsConsentAccepted = _settings.TermsAccepted;

        SearchVm = new SearchViewModel(
            _searchService,
            _settingsService,
            _settings,
            _platformHost,
            onStreamResult: StreamTorrentResultAsync,
            onDownloadResult: DownloadTorrentResultAsync,
            showToastInfo: ShowToastInfo,
            showToastError: ShowToastError,
            onOpenMagnetPrompt: OpenMagnetModal,
            onOpenTorrentFile: OpenTorrentFilePromptAsync,
            libraryService: _libraryService,
            onStreamResultWithContext: StreamSearchResultWithContextAsync);

        LibraryVm = new LibraryViewModel(
            _libraryService,
            onStartPlayback: StartStreamWithContextAsync,
            onDownloadTorrent: DownloadTorrentResultAsync,
            showToastInfo: ShowToastInfo,
            showToastError: ShowToastError,
            onSearchRawTorrents: SearchRawTorrentsFromLibraryAsync);

        DownloadsVm = new DownloadsViewModel(
            _engine,
            _settings,
            _platformHost,
            showConfirmDialog: ShowConfirmDialog,
            onPlayDownload: PlayDownloadAsync,
            showToastInfo: ShowToastInfo,
            showToastError: ShowToastError);

        SettingsVm = new SettingsViewModel(
            _settingsService,
            _settings,
            _engine,
            _providerConfigManager,
            _platformHost,
            onConsentRevoked: () => IsConsentAccepted = false,
            onDownloadDirectoryChanged: () => DownloadsVm.RefreshDownloadDirectory(),
            showToastSuccess: ShowToastSuccess,
            showToastError: ShowToastError);

        _engine.AggregateStatsUpdated += OnAggregateStatsUpdated;
        _engine.ActiveStreamStatsUpdated += stats => _platformHost.UpdatePlayerStreamStats(stats);
        _engine.EngineError += msg => ShowToastError("Engine Error", msg);

        _platformHost.PlayerStateChanged += (isOpen, title) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsPlayerActive = isOpen;
                NowPlayingTitle = title;
            });
        };

        _providerConfigManager.UpdateAvailable += OnProviderUpdateAvailable;
    }

    partial void OnActiveTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearchTab));
        OnPropertyChanged(nameof(IsLibraryTab));
        OnPropertyChanged(nameof(IsDownloadsTab));
        OnPropertyChanged(nameof(IsSettingsTab));

        if (value == "Library" && IsConsentAccepted)
            _ = LibraryVm.EnsureLoadedAsync();
    }

    partial void OnIsSidebarCollapsedChanged(bool value) => OnPropertyChanged(nameof(SidebarWidth));
    partial void OnActiveDownloadCountChanged(int value) => OnPropertyChanged(nameof(HasActiveDownloadBadge));
    partial void OnActiveConfirmDialogChanged(ConfirmDialogRequest? value)
    {
        OnPropertyChanged(nameof(IsConfirmDialogVisible));
        OnPropertyChanged(nameof(ConfirmDialogHasSecondary));
    }
    partial void OnFilePickerSearchQueryChanged(string value) => RefreshFilePickerOptions();

    private void RefreshFilePickerOptions()
    {
        var q = (FilePickerSearchQuery ?? string.Empty).Trim();
        FilePickerOptions.Clear();
        foreach (var opt in _allFilePickerOptions)
        {
            if (string.IsNullOrEmpty(q) ||
                opt.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                opt.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilePickerOptions.Add(opt);
            }
        }
    }

    public bool HandleGlobalKey(string keyName, bool ctrlOrMeta, bool shift)
    {
        if (keyName == "Escape")
        {
            if (IsConfirmDialogVisible)
            {
                ConfirmDialogCancel();
                return true;
            }
            if (IsMagnetModalVisible)
            {
                CloseMagnetModal();
                return true;
            }
            if (IsFilePickerVisible)
            {
                CancelFilePicker();
                return true;
            }
            if (IsLibraryTab && LibraryVm.IsDetailOpen)
            {
                LibraryVm.CloseDetailsCommand.Execute(null);
                return true;
            }
            return false;
        }

        if (!ctrlOrMeta) return false;

        switch (keyName)
        {
            case "F":
                ActiveTab = "Search";
                FocusSearchRequested?.Invoke();
                return true;
            case "L":
                OpenMagnetModal();
                return true;
            case "O":
                _ = OpenTorrentFilePromptAsync();
                return true;
            case "D1":
            case "NumPad1":
                ActiveTab = "Search";
                return true;
            case "D2":
            case "NumPad2":
                ActiveTab = "Downloads";
                return true;
            case "D3":
            case "NumPad3":
            case "OemComma":
                ActiveTab = "Settings";
                return true;
            case "D4":
            case "NumPad4":
                ActiveTab = "Library";
                return true;
            default:
                return false;
        }
    }

    public async Task InitializeAsync()
    {
        _platformHost.ApplyThemeMode(_settings.ThemeMode);
        await _engine.ApplyRuntimeSettingsAsync(_settings);

        _ = Task.Run(async () =>
        {
            try
            {
                await _providerConfigManager.CheckForUpdateAsync(_settings.ProviderConfigUrl);
            }
            catch
            {
                // Silent on startup failure; user can check manually in Settings
            }
        });

        if (IsConsentAccepted)
        {
            _ = LibraryVm.EnsureLoadedAsync();
        }
    }

    public void ShowConfirmDialog(ConfirmDialogRequest request)
    {
        Dispatcher.UIThread.Post(() => ActiveConfirmDialog = request);
    }

    [RelayCommand]
    private async Task ConfirmDialogPrimaryAsync()
    {
        var req = ActiveConfirmDialog;
        ActiveConfirmDialog = null;
        if (req != null)
            await req.OnPrimary();
    }

    [RelayCommand]
    private async Task ConfirmDialogSecondaryAsync()
    {
        var req = ActiveConfirmDialog;
        ActiveConfirmDialog = null;
        if (req?.OnSecondary != null)
            await req.OnSecondary();
    }

    [RelayCommand]
    private void ConfirmDialogCancel() => ActiveConfirmDialog = null;

    [RelayCommand]
    private void DismissToast(ToastNotificationItem? toast)
    {
        if (toast != null)
            ActiveToasts.Remove(toast);
    }

    [RelayCommand]
    private void InvokeToastAction(ToastNotificationItem? toast)
    {
        if (toast == null) return;
        ActiveToasts.Remove(toast);
        toast.OnAction?.Invoke();
    }

    private void OnProviderUpdateAvailable(ProviderUpdateInfo info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _pendingProviderUpdate = info;
            ProviderUpdateBannerText = $"New provider updates available (v{info.AvailableVersion})";
            ProviderUpdateReleaseNotes = info.ReleaseNotes;
            IsProviderUpdateBannerVisible = true;
        });
    }

    [RelayCommand]
    private async Task DownloadProviderUpdateAsync()
    {
        if (IsDownloadingProviderUpdate) return;
        IsDownloadingProviderUpdate = true;
        try
        {
            var applied = await _providerConfigManager.DownloadAndApplyUpdateAsync(_pendingProviderUpdate, _settings.ProviderConfigUrl);
            IsProviderUpdateBannerVisible = false;
            _pendingProviderUpdate = null;
            SettingsVm.RefreshProviderConfigStatus();
            ShowToastSuccess("Providers Updated", $"Hot-reloaded provider catalog v{applied.Version} (no restart needed).");
        }
        catch (Exception ex)
        {
            ShowToastError("Update Failed", ex.Message);
        }
        finally
        {
            IsDownloadingProviderUpdate = false;
        }
    }

    [RelayCommand]
    private void DismissProviderUpdate()
    {
        IsProviderUpdateBannerVisible = false;
        _providerConfigManager.DismissPendingUpdate();
    }

    [RelayCommand]
    private void AcceptTerms()
    {
        _settings.TermsAccepted = true;
        _settingsService.Save(_settings);
        IsConsentAccepted = true;
        _ = LibraryVm.EnsureLoadedAsync();
    }

    [RelayCommand]
    private void SelectTab(string tab)
    {
        if (!string.IsNullOrWhiteSpace(tab))
            ActiveTab = tab;
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void FocusPlayer() => _platformHost.FocusPlayerWindow();

    [RelayCommand]
    public void OpenMagnetModal()
    {
        MagnetModalInput = string.Empty;
        IsMagnetModalVisible = true;
    }

    [RelayCommand]
    private void CloseMagnetModal() => IsMagnetModalVisible = false;

    [RelayCommand]
    private async Task StreamFromMagnetModalAsync()
    {
        var uri = MagnetModalInput.Trim();
        if (!uri.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            ShowToastError("Invalid Magnet", "Enter a valid magnet:? URI.");
            return;
        }
        IsMagnetModalVisible = false;
        await StartStreamFromMagnetAsync(uri, "Direct Magnet Stream");
    }

    [RelayCommand]
    private async Task DownloadFromMagnetModalAsync()
    {
        var uri = MagnetModalInput.Trim();
        if (!uri.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            ShowToastError("Invalid Magnet", "Enter a valid magnet:? URI.");
            return;
        }
        IsMagnetModalVisible = false;
        try
        {
            var vm = await _engine.StartDownloadAsync(uri, null, _settings.DownloadDirectory);
            ActiveTab = "Downloads";
            ShowToastSuccess("Download Started", vm.Name);
        }
        catch (Exception ex)
        {
            ShowToastError("Download Failed", ex.Message);
        }
    }

    public async Task OpenTorrentFilePromptAsync()
    {
        var path = await _platformHost.PickTorrentFileAsync();
        if (!string.IsNullOrWhiteSpace(path))
            await HandleIncomingPayloadAsync(path);
    }

    public Task HandleIncomingPayloadAsync(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return Task.CompletedTask;
        var trimmed = payload.Trim();
        var isMagnet = trimmed.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        var isTorrent = trimmed.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed);
        if (!isMagnet && !isTorrent) return Task.CompletedTask;

        var label = isTorrent ? Path.GetFileName(trimmed) : "Magnet Link";
        ShowConfirmDialog(new ConfirmDialogRequest(
            Title: "Open Torrent",
            Message: $"How would you like to open \"{label}\"?",
            PrimaryLabel: "Stream Now",
            OnPrimary: async () =>
            {
                if (isMagnet) await StartStreamFromMagnetAsync(trimmed, label);
                else await StartStreamFromTorrentFileAsync(trimmed, label);
            },
            SecondaryLabel: "Download",
            OnSecondary: async () =>
            {
                try
                {
                    var vm = isMagnet
                        ? await _engine.StartDownloadAsync(trimmed, null, _settings.DownloadDirectory)
                        : await _engine.StartDownloadFromTorrentFileAsync(trimmed, null, _settings.DownloadDirectory);
                    ActiveTab = "Downloads";
                    ShowToastSuccess("Download Started", vm.Name);
                }
                catch (Exception ex)
                {
                    ShowToastError("Download Failed", ex.Message);
                }
            }));
        return Task.CompletedTask;
    }

    // ─── File Picker Overlay (Cancellation-Safe) ─────────────────────────────

    public Task<MediaFileOption?> PickMediaFileAsync(
        string title,
        IReadOnlyList<MediaFileOption> options,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<MediaFileOption?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _filePickerTcs?.TrySetResult(null);
        _filePickerTcs = tcs;

        var reg = ct.Register(() =>
        {
            tcs.TrySetResult(null);
            Dispatcher.UIThread.Post(() => IsFilePickerVisible = false);
        });

        Dispatcher.UIThread.Post(() =>
        {
            _allFilePickerOptions = options.ToList();
            FilePickerTitle = title;
            FilePickerSearchQuery = string.Empty;
            ShowFilePickerSearch = _allFilePickerOptions.Count > 5;
            RefreshFilePickerOptions();
            IsFilePickerVisible = true;
        });

        return AwaitAndDisposeRegAsync(tcs.Task, reg);

        static async Task<MediaFileOption?> AwaitAndDisposeRegAsync(Task<MediaFileOption?> task, CancellationTokenRegistration r)
        {
            try { return await task; }
            finally { r.Dispose(); }
        }
    }

    [RelayCommand]
    private void SelectFilePickerOption(MediaFileOption? option)
    {
        IsFilePickerVisible = false;
        _filePickerTcs?.TrySetResult(option);
        _filePickerTcs = null;
    }

    [RelayCommand]
    private void CancelFilePicker()
    {
        IsFilePickerVisible = false;
        _filePickerTcs?.TrySetResult(null);
        _filePickerTcs = null;
    }

    // ─── Stream & Download Orchestration ─────────────────────────────────────

    private async Task<string?> ResolveMagnetForResultAsync(TorrentResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Magnet))
            return result.Magnet;

        if (!string.IsNullOrWhiteSpace(result.Desc))
        {
            ShowToastInfo("Resolving Magnet", $"Fetching magnet from {result.Provider}…");
            var resolved = await _searchService.ResolveMagnetLinkAsync(result.Desc, result.Title);
            result.Magnet = resolved;
            return resolved;
        }

        return null;
    }

    private async Task DownloadTorrentResultAsync(TorrentResult result)
    {
        try
        {
            var magnet = await ResolveMagnetForResultAsync(result);
            if (string.IsNullOrWhiteSpace(magnet))
            {
                ShowToastError("No Magnet Link", "Could not resolve a magnet URI for this result.");
                return;
            }
            var vm = await _engine.StartDownloadAsync(magnet, result.Title, _settings.DownloadDirectory);
            ActiveTab = "Downloads";
            ShowToastSuccess("Download Added", vm.Name);
        }
        catch (Exception ex)
        {
            ShowToastError("Download Failed", ex.Message);
        }
    }

    private async Task SearchRawTorrentsFromLibraryAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        ActiveTab = "Search";
        SearchVm.Query = query;
        await SearchVm.ExecuteSearchAsync(query, recordHistory: true);
    }

    private async Task StreamSearchResultWithContextAsync(
        TorrentResult result,
        MediaMetadata? media,
        IReadOnlyList<TorrentResult> allResults)
    {
        var (active, ranked) = LibraryService.BuildQualityCandidatesForSearch(result, allResults, media);
        var (season, episode) = LibraryService.TryExtractSeasonEpisode(result.Title);
        var isSeries = (media != null && string.Equals(media.Type, "series", StringComparison.OrdinalIgnoreCase)) ||
                       (season.HasValue && episode.HasValue);

        var epTitle = isSeries && season.HasValue && episode.HasValue
            ? media?.Episodes?.FirstOrDefault(e => e.Season == season.Value && e.Episode == episode.Value)?.DisplayTitle
            : null;

        var titleBase = !string.IsNullOrWhiteSpace(media?.Name) ? media!.Name : result.Title;
        var epSuffix = season.HasValue && episode.HasValue ? $" · S{season.Value:00}E{episode.Value:00}" : string.Empty;
        var displayTitle = !string.IsNullOrWhiteSpace(media?.Name)
            ? (string.IsNullOrWhiteSpace(epTitle) ? $"{titleBase}{epSuffix}" : $"{titleBase}{epSuffix} — {epTitle}")
            : result.Title;

        var streamKey = LibraryService.MakeWatchKey(
            media?.ImdbId,
            isSeries ? "series" : "movie",
            season,
            episode,
            active.MagnetUri,
            titleBase);

        double resumeSeconds = 0;
        var history = _libraryService.FindWatchHistoryForItem(media?.ImdbId, titleBase);
        if (history != null && !history.IsCompleted && history.PositionSeconds >= 10)
        {
            if (!isSeries || (history.Season == season && history.Episode == episode))
                resumeSeconds = history.PositionSeconds;
        }

        var context = new StreamPlaybackContext
        {
            StreamKey = streamKey,
            DisplayTitle = displayTitle,
            Media = media,
            LibraryItem = media != null ? LibraryItem.FromMediaMetadata(media) : null,
            Season = season,
            Episode = episode,
            EpisodeTitle = epTitle,
            ResumeAtSeconds = resumeSeconds,
            ActiveCandidate = active,
            RankedCandidates = ranked
        };

        await StartStreamWithContextAsync(context);
    }

    private async Task StartStreamWithContextAsync(StreamPlaybackContext context)
    {
        var active = context.ActiveCandidate ?? LibraryService.SelectBestInitialCandidate(context.RankedCandidates);
        if (active == null)
        {
            ShowToastError("Cannot Stream", $"No playable torrent candidate found for \"{context.DisplayTitle}\".");
            return;
        }

        context.ActiveCandidate = active;
        _activeStreamStartCts?.Cancel();
        _activeStreamStartCts?.Dispose();
        _activeStreamStartCts = new CancellationTokenSource();
        var myCts = _activeStreamStartCts;
        var ct = myCts.Token;

        var magnetUri = active.MagnetUri;
        if (string.IsNullOrWhiteSpace(magnetUri))
        {
            magnetUri = await ResolveMagnetForResultAsync(active.Result);
            active.MagnetUri = magnetUri;
        }

        if (string.IsNullOrWhiteSpace(magnetUri))
        {
            // Mark dead and try next eligible candidate once if available
            context.TriedMagnetKeys.Add(MediaQualityHelper.GetCandidateKey(active));
            var alt = context.RankedCandidates.FirstOrDefault(c =>
                !context.TriedMagnetKeys.Contains(MediaQualityHelper.GetCandidateKey(c)) &&
                (!string.IsNullOrWhiteSpace(c.MagnetUri) || !string.IsNullOrWhiteSpace(c.Result.Desc)));
            if (alt != null)
            {
                context.ActiveCandidate = alt;
                await StartStreamWithContextAsync(context);
                return;
            }

            ShowToastError("Cannot Stream", "Could not resolve a valid magnet link for any eligible torrent.");
            return;
        }

        context.TriedMagnetKeys.Add(MediaQualityHelper.GetCandidateKey(active));

        double lastKnownDuration = 0;
        double lastSavedPos = context.ResumeAtSeconds;
        long lastDiskSaveTicks = 0;
        int? resolvedFileIndex = active.PreferredFileIndex;

        void PersistProgress(double posSec, double durSec, bool forceFlush)
        {
            if (posSec >= 0)
                context.ResumeAtSeconds = posSec;
            if (durSec > 1)
                lastKnownDuration = durSec;

            var nowTicks = Environment.TickCount64;
            var movedFar = Math.Abs(posSec - lastSavedPos) >= 15;
            var nearCompletion = lastKnownDuration > 60 && posSec / lastKnownDuration >= 0.92;
            var shouldFlush = forceFlush || nearCompletion || (movedFar && nowTicks - lastDiskSaveTicks >= 15_000);
            if (shouldFlush)
            {
                lastDiskSaveTicks = nowTicks;
                lastSavedPos = posSec;
            }

            _libraryService.RecordWatchProgress(new WatchHistoryEntry
            {
                Key = context.StreamKey,
                ImdbId = context.Media?.ImdbId,
                Type = context.Media?.Type ?? (context.Season.HasValue ? "series" : "movie"),
                Title = !string.IsNullOrWhiteSpace(context.Media?.Name) ? context.Media!.Name : context.DisplayTitle,
                EpisodeTitle = context.EpisodeTitle,
                Season = context.Season,
                Episode = context.Episode,
                Poster = context.Media?.Poster,
                Rating = context.Media?.Rating,
                Year = context.Media?.Year,
                Runtime = context.Media?.Runtime,
                Genres = context.Media?.Genres?.ToList() ?? new(),
                Description = context.Media?.Description,
                PositionSeconds = Math.Max(0, context.ResumeAtSeconds),
                DurationSeconds = Math.Max(0, lastKnownDuration),
                LastMagnetUri = magnetUri,
                LastTorrentTitle = active.Title,
                LastQualityLabel = active.QualityLabel,
                PreferredFileIndex = resolvedFileIndex
            }, flush: shouldFlush);
        }

        _platformHost.ShowPlayerConnecting(
            context.DisplayTitle,
            onStopRequested: async () =>
            {
                myCts.Cancel();
                await _engine.StopActiveStreamAsync();
            },
            playbackContext: context);

        try
        {
            var handle = await _engine.StartStreamAsync(
                magnetUri,
                context.DisplayTitle,
                options =>
                {
                    var matchingEp = LibraryService.FindMatchingEpisodeFile(options, context.Season, context.Episode);
                    if (matchingEp != null)
                        return Task.FromResult<MediaFileOption?>(matchingEp);
                    return _platformHost.PickMediaFileInPlayerAsync(context.DisplayTitle, options, ct);
                },
                active.PreferredFileIndex,
                ct);

            if (handle == null)
            {
                await _platformHost.ClosePlayerWindowAsync();
                ShowToastActionError(
                    "Not Streamable",
                    $"No playable audio or video files were found in \"{context.DisplayTitle}\".",
                    "Download Instead",
                    () => _ = DownloadDirectMagnetAsync(magnetUri, context.DisplayTitle));
                return;
            }

            resolvedFileIndex = handle.CurrentFile.FileIndex;
            // Record initial watch entry cleanly once the stream resolves
            PersistProgress(context.ResumeAtSeconds, lastKnownDuration, forceFlush: true);

            _platformHost.ShowPlayerStream(
                handle,
                onStopRequested: async () =>
                {
                    PersistProgress(context.ResumeAtSeconds, lastKnownDuration, forceFlush: true);
                    myCts.Cancel();
                    await _engine.StopActiveStreamAsync();
                },
                onSelectEpisode: async fileIdx =>
                {
                    var nextFileContext = new StreamPlaybackContext
                    {
                        StreamKey = context.StreamKey,
                        DisplayTitle = context.DisplayTitle,
                        Media = context.Media,
                        LibraryItem = context.LibraryItem,
                        Season = context.Season,
                        Episode = context.Episode,
                        EpisodeTitle = context.EpisodeTitle,
                        ResumeAtSeconds = 0,
                        ActiveCandidate = new StreamQualityCandidate
                        {
                            Result = active.Result,
                            Tier = active.Tier,
                            QualityLabel = active.QualityLabel,
                            MagnetUri = handle.MagnetUri,
                            PreferredFileIndex = fileIdx
                        },
                        RankedCandidates = context.RankedCandidates
                    };
                    await StartStreamWithContextAsync(nextFileContext);
                },
                onSaveToDownloads: async () =>
                {
                    var saved = await _engine.SaveActiveStreamToDownloadsAsync(_settings.DownloadDirectory);
                    if (saved != null)
                    {
                        ShowToastSuccess("Saved to Downloads", $"Now saving \"{saved.Name}\" to your downloads folder without interrupting playback.");
                        return true;
                    }
                    return false;
                },
                playbackContext: context,
                onPlaybackProgress: (posSec, durSec) => PersistProgress(posSec, durSec, forceFlush: false));
        }
        catch (OperationCanceledException)
        {
            // User closed player, switched quality, or canceled picker
        }
        catch (Exception ex)
        {
            await _platformHost.ClosePlayerWindowAsync();
            ShowToastActionError(
                "Stream Unavailable",
                ex.Message,
                "Download Instead",
                () => _ = DownloadDirectMagnetAsync(magnetUri, context.DisplayTitle));
        }
    }

    private async Task StreamTorrentResultAsync(TorrentResult result)
    {
        await StreamSearchResultWithContextAsync(result, SearchVm.MediaDossier, []);
    }

    private async Task PlayDownloadAsync(DownloadItemViewModel item)
    {
        await StartStreamAsyncCore(
            item.Name,
            fallbackMagnet: item.MagnetUri,
            starter: (pick, ct) => _engine.OpenDownloadInPlayerAsync(item.Id, pick, ct));
    }

    private async Task StartStreamFromMagnetAsync(string magnetUri, string title, int? preferredFileIndex = null)
    {
        await StartStreamAsyncCore(
            title,
            fallbackMagnet: magnetUri,
            starter: (pick, ct) => _engine.StartStreamAsync(magnetUri, title, pick, preferredFileIndex, ct));
    }

    private async Task StartStreamFromTorrentFileAsync(string torrentPath, string title)
    {
        await StartStreamAsyncCore(
            title,
            fallbackMagnet: null,
            starter: (pick, ct) => _engine.StartStreamFromTorrentFileAsync(torrentPath, title, pick, null, ct));
    }

    private async Task StartStreamAsyncCore(
        string title,
        string? fallbackMagnet,
        Func<Func<IReadOnlyList<MediaFileOption>, Task<MediaFileOption?>>, CancellationToken, Task<ActiveStreamHandle?>> starter)
    {
        _activeStreamStartCts?.Cancel();
        _activeStreamStartCts?.Dispose();
        _activeStreamStartCts = new CancellationTokenSource();
        var ct = _activeStreamStartCts.Token;

        _platformHost.ShowPlayerConnecting(title, async () =>
        {
            _activeStreamStartCts?.Cancel();
            await _engine.StopActiveStreamAsync();
        });

        try
        {
            var handle = await starter(options => _platformHost.PickMediaFileInPlayerAsync(title, options, ct), ct);
            if (handle == null)
            {
                await _platformHost.ClosePlayerWindowAsync();
                ShowToastActionError(
                    "Not Streamable",
                    $"No playable audio or video files were found in \"{title}\".",
                    "Download Instead",
                    () =>
                    {
                        if (!string.IsNullOrWhiteSpace(fallbackMagnet))
                            _ = DownloadDirectMagnetAsync(fallbackMagnet, title);
                    });
                return;
            }

            _platformHost.ShowPlayerStream(
                handle,
                onStopRequested: async () =>
                {
                    _activeStreamStartCts?.Cancel();
                    await _engine.StopActiveStreamAsync();
                },
                onSelectEpisode: async fileIdx =>
                {
                    await StartStreamFromMagnetAsync(handle.MagnetUri, handle.Title, preferredFileIndex: fileIdx);
                },
                onSaveToDownloads: async () =>
                {
                    var saved = await _engine.SaveActiveStreamToDownloadsAsync(_settings.DownloadDirectory);
                    if (saved != null)
                    {
                        ShowToastSuccess("Saved to Downloads", $"Now saving \"{saved.Name}\" to your downloads folder without interrupting playback.");
                        return true;
                    }
                    return false;
                });
        }
        catch (OperationCanceledException)
        {
            // User closed player or canceled picker
        }
        catch (Exception ex)
        {
            await _platformHost.ClosePlayerWindowAsync();
            if (!string.IsNullOrWhiteSpace(fallbackMagnet))
            {
                ShowToastActionError(
                    "Stream Unavailable",
                    ex.Message,
                    "Download Instead",
                    () => _ = DownloadDirectMagnetAsync(fallbackMagnet, title));
            }
            else
            {
                ShowToastError("Stream Unavailable", ex.Message);
            }
        }
    }

    private async Task DownloadDirectMagnetAsync(string magnetUri, string title)
    {
        try
        {
            var vm = await _engine.StartDownloadAsync(magnetUri, title, _settings.DownloadDirectory);
            ActiveTab = "Downloads";
            ShowToastSuccess("Download Started", vm.Name);
        }
        catch (Exception ex)
        {
            ShowToastError("Download Failed", ex.Message);
        }
    }

    private void OnAggregateStatsUpdated(AggregateDownloadStats stats)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ActiveDownloadCount = stats.ActiveCount;
            SidebarSpeedLabel = stats.TotalDownloadRateBytes > 0
                ? $"↓ {SearchService.HumanizeSize(stats.TotalDownloadRateBytes)}/s"
                : string.Empty;
            DownloadsVm.UpdateAggregateStats(stats);
            _platformHost.UpdateAggregateDownloadStatus(stats);
        });
    }

    // ─── Reliable Global Toast Notifications (Visible Across All Tabs) ───────

    private void EnqueueToast(ToastNotificationItem item, int durationSeconds)
    {
        Dispatcher.UIThread.Post(() =>
        {
            while (ActiveToasts.Count >= 4)
                ActiveToasts.RemoveAt(0);
            ActiveToasts.Add(item);

            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(durationSeconds));
                Dispatcher.UIThread.Post(() => ActiveToasts.Remove(item));
            });
        });
    }

    public void ShowToastInfo(string title, string content)
        => EnqueueToast(new ToastNotificationItem { Title = title, Message = content, AccentBorderHex = "#3B82F6" }, 4);

    public void ShowToastSuccess(string title, string content)
        => EnqueueToast(new ToastNotificationItem { Title = title, Message = content, AccentBorderHex = "#22C55E" }, 4);

    public void ShowToastError(string title, string content)
        => EnqueueToast(new ToastNotificationItem { Title = title, Message = content, AccentBorderHex = "#E11D48" }, 6);

    public void ShowToastActionError(string title, string content, string actionLabel, Action onAction)
        => EnqueueToast(new ToastNotificationItem
        {
            Title = title,
            Message = content,
            AccentBorderHex = "#E11D48",
            ActionLabel = actionLabel,
            OnAction = onAction
        }, 8);
}
