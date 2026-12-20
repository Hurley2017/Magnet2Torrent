using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;

namespace MyTorrent.UI.ViewModels;

public sealed partial class SearchViewModel : ObservableObject
{
    private static readonly Regex HighDefRegex = new(@"\b(2160p|4k|uhd|1080p)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly SearchService _searchService;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly IAppPlatformHost _platformHost;
    private readonly LibraryService? _libraryService;
    private readonly Func<TorrentResult, Task> _onStreamResult;
    private readonly Func<TorrentResult, MediaMetadata?, IReadOnlyList<TorrentResult>, Task>? _onStreamResultWithContext;
    private readonly Func<TorrentResult, Task> _onDownloadResult;
    private readonly Action<string, string> _showToastInfo;
    private readonly Action<string, string> _showToastError;
    private readonly Action _onOpenMagnetPrompt;
    private readonly Func<Task> _onOpenTorrentFile;

    private readonly SearchNavigationHistory _history = new();
    private readonly List<TorrentResult> _allRawResults = new();
    private readonly HashSet<string> _seenResultKeys = new(StringComparer.OrdinalIgnoreCase);
    private SearchResponse? _currentResponse;
    private CancellationTokenSource? _searchCts;
    private long _searchGeneration;
    private volatile bool _currentSearchFinalized;
    private long _posterGeneration;

    [ObservableProperty] private string _query = string.Empty;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private bool _hasSearched;
    [ObservableProperty] private bool _canGoBack;
    [ObservableProperty] private string _statusSummary = string.Empty;
    [ObservableProperty] private bool _isProviderStripExpanded;
    [ObservableProperty] private string _sourceStatusLabel = "Source Status";
    [ObservableProperty] private bool _hasProviderWarnings;
    [ObservableProperty] private string _selectedSort = "Best Match";
    [ObservableProperty] private bool _filterExactOnly;
    [ObservableProperty] private bool _filterHighDefOnly;
    [ObservableProperty] private string _selectedProviderFilter = "All";
    [ObservableProperty] private string _resultFilterText = string.Empty;
    [ObservableProperty] private bool _showAllResults;
    [ObservableProperty] private int _totalFilteredCount;
    [ObservableProperty] private MediaMetadata? _mediaDossier;
    [ObservableProperty] private Bitmap? _posterBitmap;
    [ObservableProperty] private bool _isPosterUnavailable;
    [ObservableProperty] private ProceduralCoverSpec? _dossierProceduralCover;
    [ObservableProperty] private bool _isDossierSynopsisExpanded;
    [ObservableProperty] private bool _isDossierCollapsed;
    [ObservableProperty] private bool _isDossierInWatchlist;

    [ObservableProperty] private ObservableCollection<TorrentResult> _filteredResults = new();
    public ObservableCollection<string> RecentSearches { get; } = new();
    public ObservableCollection<ProviderStat> ProviderStats { get; } = new();
    public ObservableCollection<string> AvailableProviderFilters { get; } = new(["All"]);

    public IReadOnlyList<string> SortOptions { get; } =
    [
        "Best Match",
        "Seeds",
        "Size",
        "Newest",
        "Speed"
    ];

    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);
    public bool ShowHomeState => !HasSearched && !IsSearching;
    public bool ShowSearchingPlaceholder => IsSearching && FilteredResults.Count == 0;
    public bool ShowEmptyResultsState => HasSearched && !IsSearching && FilteredResults.Count == 0;
    public bool ShowResultsList => !ShowHomeState && !ShowSearchingPlaceholder && !ShowEmptyResultsState;
    public bool HasMediaDossier => MediaDossier != null;
    public bool ShowExpandedDossier => HasMediaDossier && !IsDossierCollapsed;
    public bool ShowCollapsedDossierBar => HasMediaDossier && IsDossierCollapsed;
    public bool HasPosterBitmap => PosterBitmap != null;
    public bool ShowDossierProceduralCover => PosterBitmap == null && IsPosterUnavailable && DossierProceduralCover != null;
    public bool ShowDossierPosterLoading => PosterBitmap == null && !IsPosterUnavailable;
    public int DossierSynopsisMaxLines => IsDossierSynopsisExpanded ? 24 : 2;
    public string DossierSynopsisToggleText => IsDossierSynopsisExpanded ? "Show less" : "Show more";
    public string DossierWatchlistLabel => IsDossierInWatchlist ? "In Watchlist" : "+ Watchlist";
    public string DossierWatchlistIcon => IsDossierInWatchlist ? "bookmark-check" : "bookmark";
    public bool HasRecentSearches => RecentSearches.Count > 0;
    public bool HasActiveFilters =>
        FilterExactOnly ||
        FilterHighDefOnly ||
        !string.IsNullOrWhiteSpace(ResultFilterText) ||
        !string.Equals(SelectedProviderFilter, "All", StringComparison.OrdinalIgnoreCase);
    public bool CanExpandResults => false;
    public string ExpandResultsLabel => string.Empty;
    public bool CanRefreshSearch => HasSearched && !IsSearching && !string.IsNullOrWhiteSpace(Query);

    public SearchViewModel(
        SearchService searchService,
        SettingsService settingsService,
        AppSettings settings,
        IAppPlatformHost platformHost,
        Func<TorrentResult, Task> onStreamResult,
        Func<TorrentResult, Task> onDownloadResult,
        Action<string, string> showToastInfo,
        Action<string, string> showToastError,
        Action onOpenMagnetPrompt,
        Func<Task> onOpenTorrentFile,
        LibraryService? libraryService = null,
        Func<TorrentResult, MediaMetadata?, IReadOnlyList<TorrentResult>, Task>? onStreamResultWithContext = null)
    {
        _searchService = searchService;
        _settingsService = settingsService;
        _settings = settings;
        _platformHost = platformHost;
        _libraryService = libraryService;
        _onStreamResult = onStreamResult;
        _onStreamResultWithContext = onStreamResultWithContext;
        _onDownloadResult = onDownloadResult;
        _showToastInfo = showToastInfo;
        _showToastError = showToastError;
        _onOpenMagnetPrompt = onOpenMagnetPrompt;
        _onOpenTorrentFile = onOpenTorrentFile;

        if (_libraryService != null)
        {
            _libraryService.LibraryStateChanged += () => Dispatcher.UIThread.Post(RefreshDossierWatchlistState);
        }

        foreach (var s in _settings.RecentSearches.Take(8))
            RecentSearches.Add(s);
    }

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasQuery));
        OnPropertyChanged(nameof(CanRefreshSearch));
    }
    partial void OnHasSearchedChanged(bool value) => NotifyVisibilityStates();
    partial void OnIsSearchingChanged(bool value) => NotifyVisibilityStates();

    private void NotifyVisibilityStates()
    {
        OnPropertyChanged(nameof(ShowHomeState));
        OnPropertyChanged(nameof(ShowSearchingPlaceholder));
        OnPropertyChanged(nameof(ShowEmptyResultsState));
        OnPropertyChanged(nameof(ShowResultsList));
        OnPropertyChanged(nameof(CanRefreshSearch));
    }

    partial void OnMediaDossierChanged(MediaMetadata? value)
    {
        IsDossierSynopsisExpanded = false;
        IsDossierCollapsed = false;
        DossierProceduralCover = value != null
            ? ProceduralCoverGenerator.Create(value.Name, value.ImdbId, value.Type)
            : null;
        IsPosterUnavailable = value != null && string.IsNullOrWhiteSpace(value.Poster);
        RefreshDossierWatchlistState();
        OnPropertyChanged(nameof(HasMediaDossier));
        OnPropertyChanged(nameof(ShowExpandedDossier));
        OnPropertyChanged(nameof(ShowCollapsedDossierBar));
        _ = LoadPosterAsync(value?.Poster);
    }

    partial void OnIsDossierInWatchlistChanged(bool value)
    {
        OnPropertyChanged(nameof(DossierWatchlistLabel));
        OnPropertyChanged(nameof(DossierWatchlistIcon));
    }

    private void RefreshDossierWatchlistState()
    {
        IsDossierInWatchlist = MediaDossier != null &&
                               (_libraryService?.IsInWatchlist(MediaDossier.ImdbId, MediaDossier.Name) ?? false);
    }

    partial void OnPosterBitmapChanged(Bitmap? value)
    {
        if (value != null)
            IsPosterUnavailable = false;
        OnPropertyChanged(nameof(HasPosterBitmap));
        OnPropertyChanged(nameof(ShowDossierProceduralCover));
        OnPropertyChanged(nameof(ShowDossierPosterLoading));
    }

    partial void OnIsPosterUnavailableChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDossierProceduralCover));
        OnPropertyChanged(nameof(ShowDossierPosterLoading));
    }

    partial void OnDossierProceduralCoverChanged(ProceduralCoverSpec? value) => OnPropertyChanged(nameof(ShowDossierProceduralCover));
    partial void OnIsDossierSynopsisExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(DossierSynopsisMaxLines));
        OnPropertyChanged(nameof(DossierSynopsisToggleText));
    }
    partial void OnIsDossierCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowExpandedDossier));
        OnPropertyChanged(nameof(ShowCollapsedDossierBar));
    }

    partial void OnSelectedSortChanged(string value) => ApplyFiltersAndSort();
    partial void OnFilterExactOnlyChanged(bool value) => ApplyFiltersAndSort();
    partial void OnFilterHighDefOnlyChanged(bool value) => ApplyFiltersAndSort();
    partial void OnResultFilterTextChanged(string value) => ApplyFiltersAndSort();
    partial void OnShowAllResultsChanged(bool value) => ApplyFiltersAndSort();
    partial void OnSelectedProviderFilterChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            SelectedProviderFilter = "All";
            return;
        }
        ApplyFiltersAndSort();
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        await ExecuteSearchAsync(Query, recordHistory: true);
    }

    [RelayCommand]
    private void CancelSearch()
    {
        if (!IsSearching) return;
        _currentSearchFinalized = true;
        _searchCts?.Cancel();
        IsSearching = false;
        StatusSummary = $"Search stopped · {_allRawResults.Count} hits kept";
        NotifyVisibilityStates();
    }

    [RelayCommand]
    private async Task RefreshSearchAsync()
    {
        if (string.IsNullOrWhiteSpace(Query)) return;
        await ExecuteSearchAsync(Query, recordHistory: false, bypassCache: true);
    }

    [RelayCommand]
    private void ClearQuery()
    {
        Query = string.Empty;
    }

    [RelayCommand]
    private async Task SearchRecentAsync(string? term)
    {
        if (string.IsNullOrWhiteSpace(term)) return;
        Query = term;
        await ExecuteSearchAsync(term, recordHistory: true);
    }

    [RelayCommand]
    private void GoBack()
    {
        if (_history.Count == 0) return;
        _searchCts?.Cancel();
        IsSearching = false;

        var (prevQuery, prevData) = _history.Pop();
        CanGoBack = _history.Count > 0;
        Query = prevQuery;
        _currentResponse = prevData;

        if (prevData == null)
        {
            HasSearched = false;
            MediaDossier = null;
            _allRawResults.Clear();
            FilteredResults.Clear();
            ProviderStats.Clear();
            StatusSummary = string.Empty;
        }
        else
        {
            ApplyCompletedResponse(prevData);
        }
    }

    [RelayCommand]
    private void ToggleProviderStrip() => IsProviderStripExpanded = !IsProviderStripExpanded;

    [RelayCommand]
    private void SetSort(string? sort)
    {
        if (!string.IsNullOrWhiteSpace(sort))
            SelectedSort = sort;
    }

    [RelayCommand]
    private void SetProviderFilter(string? provider)
    {
        if (!string.IsNullOrWhiteSpace(provider))
            SelectedProviderFilter = provider;
    }

    [RelayCommand]
    private void ToggleExactFilter() => FilterExactOnly = !FilterExactOnly;

    [RelayCommand]
    private void ToggleHdFilter() => FilterHighDefOnly = !FilterHighDefOnly;

    [RelayCommand]
    private void ResetFilters()
    {
        FilterExactOnly = false;
        FilterHighDefOnly = false;
        ResultFilterText = string.Empty;
        SelectedProviderFilter = "All";
    }

    [RelayCommand]
    private void ExpandResults() => ShowAllResults = true;

    [RelayCommand]
    private void ToggleDossierSynopsis() => IsDossierSynopsisExpanded = !IsDossierSynopsisExpanded;

    [RelayCommand]
    private void ToggleDossierCollapsed() => IsDossierCollapsed = !IsDossierCollapsed;

    [RelayCommand]
    private void ToggleDossierWatchlist()
    {
        if (MediaDossier == null || _libraryService == null) return;
        var reason = string.IsNullOrWhiteSpace(Query) ? "From Search" : $"Searched \"{Query.Trim()}\"";
        var saved = _libraryService.ToggleWatchlistFromMedia(MediaDossier, reason);
        IsDossierInWatchlist = saved;
        _showToastInfo(
            saved ? "Added to Watchlist" : "Removed from Watchlist",
            MediaDossier.Name);
    }

    [RelayCommand]
    private void SelectProviderStat(ProviderStat? stat)
    {
        if (stat == null || string.IsNullOrWhiteSpace(stat.Name)) return;
        if (string.Equals(SelectedProviderFilter, stat.Name, StringComparison.OrdinalIgnoreCase))
        {
            SelectedProviderFilter = "All";
        }
        else
        {
            if (!AvailableProviderFilters.Contains(stat.Name))
                AvailableProviderFilters.Add(stat.Name);
            SelectedProviderFilter = stat.Name;
        }
    }

    [RelayCommand]
    private async Task StreamResultAsync(TorrentResult? result)
    {
        if (result == null) return;
        if (_onStreamResultWithContext != null)
            await _onStreamResultWithContext(result, MediaDossier, _allRawResults.ToList());
        else
            await _onStreamResult(result);
    }

    [RelayCommand]
    private async Task DownloadResultAsync(TorrentResult? result)
    {
        if (result == null) return;
        await _onDownloadResult(result);
    }

    [RelayCommand]
    private async Task CopyMagnetAsync(TorrentResult? result)
    {
        if (result == null) return;
        try
        {
            var magnet = result.Magnet;
            if (string.IsNullOrWhiteSpace(magnet) && !string.IsNullOrWhiteSpace(result.Desc))
            {
                _showToastInfo("Resolving Magnet", $"Fetching magnet link from {result.Provider}…");
                magnet = await _searchService.ResolveMagnetLinkAsync(result.Desc, result.Title);
                result.Magnet = magnet;
            }

            if (string.IsNullOrWhiteSpace(magnet))
            {
                _showToastError("No Magnet Found", "This entry does not expose a magnet URI.");
                return;
            }

            await _platformHost.CopyToClipboardAsync(magnet);
            result.IsCopied = true;
            _showToastInfo("Copied Magnet", $"Copied magnet URI for {result.Title}");
            _ = Task.Run(async () =>
            {
                await Task.Delay(1800);
                Dispatcher.UIThread.Post(() => result.IsCopied = false);
            });
        }
        catch (Exception ex)
        {
            _showToastError("Copy Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenMagnetPrompt() => _onOpenMagnetPrompt();

    [RelayCommand]
    private Task OpenTorrentFileAsync() => _onOpenTorrentFile();

    [RelayCommand]
    private void ClearRecentSearches()
    {
        RecentSearches.Clear();
        _settings.RecentSearches.Clear();
        _settingsService.Save(_settings);
        OnPropertyChanged(nameof(HasRecentSearches));
    }

    public async Task ExecuteSearchAsync(string rawQuery, bool recordHistory, bool bypassCache = false)
    {
        var trimmed = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;

        if (recordHistory)
        {
            _history.RecordNavigation(trimmed, _currentResponse);
            CanGoBack = _history.Count > 0;
        }

        RecordRecentSearch(trimmed);

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;
        var myGen = Interlocked.Increment(ref _searchGeneration);
        _currentSearchFinalized = false;

        IsSearching = true;
        HasSearched = true;
        MediaDossier = null;
        ShowAllResults = false;
        ResultFilterText = string.Empty;
        _allRawResults.Clear();
        _seenResultKeys.Clear();
        FilteredResults.Clear();
        ProviderStats.Clear();
        ResetProviderFilterOptions();
        NotifyVisibilityStates();

        var providers = _searchService.Providers;
        foreach (var p in providers)
            ProviderStats.Add(new ProviderStat { Name = p.Name, Status = "loading" });

        var completedCount = 0;
        var totalProviders = providers.Count;
        SourceStatusLabel = $"Sources (0/{totalProviders})";
        HasProviderWarnings = false;
        StatusSummary = $"Searching {totalProviders} public sources for \"{trimmed}\"…";

        try
        {
            var response = await _searchService.SearchProgressiveAsync(
                trimmed,
                onProviderCompleted: (stat, items) =>
                {
                    if (ct.IsCancellationRequested || _currentSearchFinalized) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ct.IsCancellationRequested || _currentSearchFinalized || myGen != Interlocked.Read(ref _searchGeneration))
                            return;
                        completedCount++;
                        ReplaceProviderStat(stat);
                        UpdateSourceStatusSummary(totalProviders);
                        if (items.Count > 0)
                        {
                            var addedAny = false;
                            foreach (var item in items)
                            {
                                var key = $"{item.Provider}|{item.Title}|{item.SizeBytes}";
                                if (_seenResultKeys.Add(key))
                                {
                                    _allRawResults.Add(item);
                                    addedAny = true;
                                }
                            }
                            if (!AvailableProviderFilters.Contains(stat.Name))
                                AvailableProviderFilters.Add(stat.Name);
                            if (addedAny)
                                ApplyFiltersAndSort();
                        }
                        StatusSummary = $"Searching… {completedCount}/{totalProviders} sources · {_allRawResults.Count} hits";
                    });
                },
                onMediaResolved: media =>
                {
                    if (ct.IsCancellationRequested || _currentSearchFinalized) return;
                    _libraryService?.RecordSearchMedia(trimmed, media);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && myGen == Interlocked.Read(ref _searchGeneration))
                            MediaDossier = media;
                    });
                },
                bypassCache: bypassCache,
                ct: ct);

            if (ct.IsCancellationRequested || myGen != Interlocked.Read(ref _searchGeneration)) return;
            _currentSearchFinalized = true;
            _currentResponse = response;
            if (response.Media != null)
                _libraryService?.RecordSearchMedia(trimmed, response.Media);
            ApplyCompletedResponse(response);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer search
        }
        catch (Exception ex)
        {
            if (myGen == Interlocked.Read(ref _searchGeneration))
            {
                _currentSearchFinalized = true;
                StatusSummary = $"Search error: {ex.Message}";
                _showToastError("Search Failed", ex.Message);
            }
        }
        finally
        {
            if (myGen == Interlocked.Read(ref _searchGeneration))
            {
                IsSearching = false;
                NotifyVisibilityStates();
            }
        }
    }

    private void ResetProviderFilterOptions()
    {
        if (AvailableProviderFilters.Count == 0 || AvailableProviderFilters[0] != "All")
        {
            AvailableProviderFilters.Clear();
            AvailableProviderFilters.Add("All");
        }
        else
        {
            while (AvailableProviderFilters.Count > 1)
                AvailableProviderFilters.RemoveAt(AvailableProviderFilters.Count - 1);
        }
        SelectedProviderFilter = "All";
    }

    private void ApplyCompletedResponse(SearchResponse response)
    {
        HasSearched = true;
        MediaDossier = response.Media;

        ProviderStats.Clear();
        ResetProviderFilterOptions();
        foreach (var stat in response.ProviderStats)
        {
            ProviderStats.Add(stat);
            if (stat.Count > 0 && !AvailableProviderFilters.Contains(stat.Name))
                AvailableProviderFilters.Add(stat.Name);
        }

        _allRawResults.Clear();
        _seenResultKeys.Clear();
        foreach (var item in response.Results)
        {
            var key = $"{item.Provider}|{item.Title}|{item.SizeBytes}";
            if (_seenResultKeys.Add(key))
                _allRawResults.Add(item);
        }
        SelectedProviderFilter = "All";
        ShowAllResults = false;
        ApplyFiltersAndSort();
        UpdateSourceStatusSummary(response.ProviderStats.Count);

        var okCount = response.ProviderStats.Count(s => s.Status == "ok");
        StatusSummary = $"{TotalFilteredCount} results ({response.TotalRawHits} raw hits) from {okCount}/{response.ProviderStats.Count} sources in {response.DurationMs / 1000.0:0.1}s";
    }

    private void UpdateSourceStatusSummary(int total)
    {
        var upCount = ProviderStats.Count(s => s.Status is "ok" or "empty");
        var warnCount = ProviderStats.Count(s => s.Status is "error" or "timeout");
        HasProviderWarnings = warnCount > 0;
        SourceStatusLabel = total > 0 ? $"Sources ({upCount}/{total})" : "Source Status";
    }

    private void ReplaceProviderStat(ProviderStat stat)
    {
        for (var i = 0; i < ProviderStats.Count; i++)
        {
            if (string.Equals(ProviderStats[i].Name, stat.Name, StringComparison.OrdinalIgnoreCase))
            {
                ProviderStats[i] = stat;
                return;
            }
        }
        ProviderStats.Add(stat);
    }

    private void ApplyFiltersAndSort()
    {
        IEnumerable<TorrentResult> seq = _allRawResults;

        if (FilterExactOnly)
            seq = seq.Where(r => r.IsExactMatch);

        if (FilterHighDefOnly)
            seq = seq.Where(r => HighDefRegex.IsMatch(r.Title));

        if (!string.IsNullOrWhiteSpace(SelectedProviderFilter) &&
            !string.Equals(SelectedProviderFilter, "All", StringComparison.OrdinalIgnoreCase))
            seq = seq.Where(r => string.Equals(r.Provider, SelectedProviderFilter, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(ResultFilterText))
        {
            var term = ResultFilterText.Trim();
            seq = seq.Where(r =>
                r.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.Provider.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        seq = SelectedSort switch
        {
            "Seeds" => seq.OrderByDescending(r => r.Seeds).ThenByDescending(r => r.TrackerCount),
            "Size" => seq.OrderByDescending(r => r.SizeBytes),
            "Newest" => seq.OrderByDescending(r => r.Time, StringComparer.OrdinalIgnoreCase).ThenByDescending(r => r.Seeds),
            "Speed" => seq.OrderByDescending(r => r.SpeedTier).ThenByDescending(r => r.Seeds),
            _ => seq.OrderByDescending(r => r.IsExactMatch).ThenByDescending(r => r.Seeds)
        };

        var allFiltered = seq.ToList();
        TotalFilteredCount = allFiltered.Count;
        for (var i = 0; i < allFiltered.Count; i++)
            allFiltered[i].RankText = (i + 1).ToString("00");

        // Replace with a fresh collection so virtualized ListBox containers always bind fresh RankText values
        FilteredResults = new ObservableCollection<TorrentResult>(allFiltered);
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(CanExpandResults));
        OnPropertyChanged(nameof(ExpandResultsLabel));
        NotifyVisibilityStates();
    }

    private void RecordRecentSearch(string query)
    {
        var existing = RecentSearches.FirstOrDefault(s => string.Equals(s, query, StringComparison.OrdinalIgnoreCase));
        if (existing != null) RecentSearches.Remove(existing);
        RecentSearches.Insert(0, query);
        while (RecentSearches.Count > 8) RecentSearches.RemoveAt(RecentSearches.Count - 1);

        _settings.RecentSearches = RecentSearches.ToList();
        _settingsService.Save(_settings);
        OnPropertyChanged(nameof(HasRecentSearches));
    }

    private async Task LoadPosterAsync(string? posterUrl)
    {
        var gen = Interlocked.Increment(ref _posterGeneration);
        if (string.IsNullOrWhiteSpace(posterUrl))
        {
            PosterBitmap = null;
            IsPosterUnavailable = MediaDossier != null;
            return;
        }

        try
        {
            var bmp = await PosterImageCache.LoadBitmapAsync(posterUrl).ConfigureAwait(false);
            if (gen != Interlocked.Read(ref _posterGeneration)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (gen == Interlocked.Read(ref _posterGeneration))
                {
                    PosterBitmap = bmp;
                    if (bmp == null)
                        IsPosterUnavailable = true;
                }
            });
        }
        catch
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (gen == Interlocked.Read(ref _posterGeneration))
                {
                    PosterBitmap = null;
                    IsPosterUnavailable = true;
                }
            });
        }
    }
}
