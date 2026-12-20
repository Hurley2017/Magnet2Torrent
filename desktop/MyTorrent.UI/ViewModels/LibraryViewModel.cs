using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;

namespace MyTorrent.UI.ViewModels;

public sealed partial class LibraryCardViewModel : ObservableObject
{
    public LibraryItem Item { get; }
    public ProceduralCoverSpec ProceduralCover { get; }

    [ObservableProperty] private Bitmap? _posterBitmap;
    [ObservableProperty] private bool _isPosterUnavailable;

    public bool HasPosterBitmap => PosterBitmap != null;
    public bool ShowProceduralCover => PosterBitmap == null && IsPosterUnavailable;
    public bool ShowPosterLoadingPlaceholder => PosterBitmap == null && !IsPosterUnavailable;
    public string WatchlistIcon => Item.IsInWatchlist ? "bookmark-check" : "bookmark";

    public LibraryCardViewModel(LibraryItem item)
    {
        Item = item;
        ProceduralCover = ProceduralCoverGenerator.Create(item.Name, item.ImdbId, item.Type);
        IsPosterUnavailable = string.IsNullOrWhiteSpace(item.Poster);
        Item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryItem.IsInWatchlist))
                OnPropertyChanged(nameof(WatchlistIcon));
        };
    }

    partial void OnPosterBitmapChanged(Bitmap? value)
    {
        if (value != null)
            IsPosterUnavailable = false;
        OnPropertyChanged(nameof(HasPosterBitmap));
        OnPropertyChanged(nameof(ShowProceduralCover));
        OnPropertyChanged(nameof(ShowPosterLoadingPlaceholder));
    }

    partial void OnIsPosterUnavailableChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowProceduralCover));
        OnPropertyChanged(nameof(ShowPosterLoadingPlaceholder));
    }
}

public sealed partial class WatchHistoryCardViewModel : ObservableObject
{
    public WatchHistoryEntry Entry { get; }
    public ProceduralCoverSpec ProceduralCover { get; }

    [ObservableProperty] private Bitmap? _posterBitmap;
    [ObservableProperty] private bool _isPosterUnavailable;

    public bool HasPosterBitmap => PosterBitmap != null;
    public bool ShowProceduralCover => PosterBitmap == null && IsPosterUnavailable;
    public bool ShowPosterLoadingPlaceholder => PosterBitmap == null && !IsPosterUnavailable;
    public bool HasQualityBadge => !string.IsNullOrWhiteSpace(Entry.LastQualityLabel);

    public WatchHistoryCardViewModel(WatchHistoryEntry entry)
    {
        Entry = entry;
        ProceduralCover = ProceduralCoverGenerator.Create(entry.Title, entry.ImdbId, entry.Type);
        IsPosterUnavailable = string.IsNullOrWhiteSpace(entry.Poster);
    }

    partial void OnPosterBitmapChanged(Bitmap? value)
    {
        if (value != null)
            IsPosterUnavailable = false;
        OnPropertyChanged(nameof(HasPosterBitmap));
        OnPropertyChanged(nameof(ShowProceduralCover));
        OnPropertyChanged(nameof(ShowPosterLoadingPlaceholder));
    }

    partial void OnIsPosterUnavailableChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowProceduralCover));
        OnPropertyChanged(nameof(ShowPosterLoadingPlaceholder));
    }
}

public sealed partial class LibraryEpisodeRowViewModel : ObservableObject
{
    public LibraryEpisodeInfo Episode { get; }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isWatchedOrCurrent;

    public string CodeLabel => Episode.CodeLabel;
    public string DisplayTitle => Episode.DisplayTitle;
    public string? Overview => Episode.Overview;
    public bool HasOverview => !string.IsNullOrWhiteSpace(Episode.Overview);
    public string? Released => Episode.Released;

    public LibraryEpisodeRowViewModel(LibraryEpisodeInfo episode)
    {
        Episode = episode;
    }
}

public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly LibraryService _libraryService;
    private readonly Func<StreamPlaybackContext, Task> _onStartPlayback;
    private readonly Func<TorrentResult, Task>? _onDownloadTorrent;
    private readonly Action<string, string> _showToastInfo;
    private readonly Action<string, string> _showToastError;
    private readonly Func<string, Task>? _onSearchRawTorrents;

    private readonly List<LibraryCardViewModel> _allWatchlist = new();
    private readonly List<LibraryCardViewModel> _allFromSearch = new();
    private readonly List<LibraryCardViewModel> _allMovies = new();
    private readonly List<LibraryCardViewModel> _allSeries = new();
    private readonly List<LibraryCardViewModel> _allSearchResults = new();

    private CancellationTokenSource? _catalogCts;
    private CancellationTokenSource? _detailCts;
    private CancellationTokenSource? _resolveCts;
    private CancellationTokenSource? _spotlightCts;
    private Task? _activeResolveTask;
    private bool _suppressSeasonAutoResolve;
    private string? _activeMovieGenre;
    private string? _activeSeriesGenre;
    private bool _moviesHasMore = true;
    private bool _seriesHasMore = true;
    private bool _searchHasMore = true;
    private readonly List<LibraryCardViewModel> _spotlightPool = new();
    private int _spotlightIndex;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _hasLoadedOnce;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _isSearchMode;
    [ObservableProperty] private bool _isSearchingCatalog;
    [ObservableProperty] private string _activeFilter = "Movie"; // Movie | Series (single toggle)

    // Featured Spotlight Banner State
    [ObservableProperty] private LibraryCardViewModel? _spotlightCard;
    [ObservableProperty] private Bitmap? _spotlightBackdropBitmap;
    [ObservableProperty] private ProceduralCoverSpec? _spotlightProceduralCover;
    [ObservableProperty] private string _spotlightPositionLabel = string.Empty;

    [ObservableProperty] private string _searchShelfTitle = "Recommended Based on Your Searches";
    [ObservableProperty] private string _moviesShelfTitle = "Recommended Movies · IMDb";
    [ObservableProperty] private string _seriesShelfTitle = "Recommended Series · IMDb";

    // Detail Modal State
    [ObservableProperty] private LibraryItem? _detailItem;
    [ObservableProperty] private Bitmap? _detailPosterBitmap;
    [ObservableProperty] private bool _isDetailPosterUnavailable;
    [ObservableProperty] private ProceduralCoverSpec? _detailProceduralCover;
    [ObservableProperty] private Bitmap? _detailBackgroundBitmap;
    [ObservableProperty] private bool _isDetailOpen;
    [ObservableProperty] private bool _isLoadingDetails;
    [ObservableProperty] private bool _isResolvingTorrents;
    [ObservableProperty] private bool _isStartingPlayback;
    [ObservableProperty] private string _torrentResolutionStatus = string.Empty;
    [ObservableProperty] private int _selectedSeason;
    [ObservableProperty] private LibraryEpisodeRowViewModel? _selectedEpisode;

    public ObservableCollection<WatchHistoryCardViewModel> ContinueWatching { get; } = new();
    public ObservableCollection<LibraryCardViewModel> FilteredWatchlistCards { get; } = new();
    public ObservableCollection<LibraryCardViewModel> FilteredFromSearchCards { get; } = new();
    public ObservableCollection<LibraryCardViewModel> FilteredMovieCards { get; } = new();
    public ObservableCollection<LibraryCardViewModel> FilteredSeriesCards { get; } = new();
    public ObservableCollection<LibraryCardViewModel> FilteredSearchResults { get; } = new();

    public ObservableCollection<int> AvailableSeasons { get; } = new();
    public ObservableCollection<LibraryEpisodeRowViewModel> SeasonEpisodes { get; } = new();
    public ObservableCollection<StreamQualityCandidate> EligibleCandidates { get; } = new();
    public ObservableCollection<string> SpotlightGenres { get; } = new();

    public bool IsFilterMovie => !IsFilterSeries;
    public bool IsFilterSeries => string.Equals(ActiveFilter, "Series", StringComparison.OrdinalIgnoreCase);

    public bool HasSpotlight => !IsSearchMode && SpotlightCard != null;
    public bool HasMultipleSpotlights => _spotlightPool.Count > 1;
    public bool HasSpotlightBackdrop => SpotlightBackdropBitmap != null;
    public bool HasSpotlightPosterFallback => SpotlightBackdropBitmap == null && SpotlightCard?.HasPosterBitmap == true;
    public string SpotlightWatchlistIcon => SpotlightCard?.WatchlistIcon ?? "bookmark";
    public string SpotlightWatchlistLabel => SpotlightCard?.Item.WatchlistButtonLabel ?? "+ Watchlist";

    public int ContinueWatchingCount => ContinueWatching.Count;
    public int WatchlistCount => FilteredWatchlistCards.Count;
    public int FromSearchCount => FilteredFromSearchCards.Count;
    public int MoviesCount => FilteredMovieCards.Count;
    public int SeriesCount => FilteredSeriesCards.Count;
    public int SearchResultsCount => FilteredSearchResults.Count;

    public bool HasContinueWatching => ContinueWatching.Count > 0;
    public bool HasWatchlist => FilteredWatchlistCards.Count > 0;
    public bool HasFromSearchCards => FilteredFromSearchCards.Count > 0;
    public bool HasMovieCards => IsFilterMovie && FilteredMovieCards.Count > 0;
    public bool HasSeriesCards => IsFilterSeries && FilteredSeriesCards.Count > 0;
    public bool HasAnyHomeContent => HasContinueWatching || HasWatchlist || HasFromSearchCards || HasMovieCards || HasSeriesCards;
    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool HasSearchResults => FilteredSearchResults.Count > 0;
    public bool ShowEmptySearchState => IsSearchMode && !IsSearchingCatalog && FilteredSearchResults.Count == 0;
    public string SearchModeTitle => $"IMDb Results for \"{SearchQuery.Trim()}\"";

    public bool HasDetailPoster => DetailPosterBitmap != null;
    public bool ShowDetailProceduralCover => DetailPosterBitmap == null && IsDetailPosterUnavailable && DetailProceduralCover != null;
    public bool ShowDetailPosterLoading => DetailPosterBitmap == null && !IsDetailPosterUnavailable;
    public bool HasDetailBackground => DetailBackgroundBitmap != null;
    public bool IsDetailSeries => string.Equals(DetailItem?.Type, "series", StringComparison.OrdinalIgnoreCase);
    public bool HasDetailSeasons => AvailableSeasons.Count > 0;
    public bool HasEligibleCandidates => EligibleCandidates.Count > 0;
    public bool ShowNoTorrentsFound => IsDetailOpen && !IsResolvingTorrents && EligibleCandidates.Count == 0;
    public string DetailWatchlistIcon => DetailItem?.IsInWatchlist == true ? "bookmark-check" : "bookmark";

    public string DetailPlayButtonText
    {
        get
        {
            if (DetailItem == null) return "Stream";

            var history = _libraryService.FindWatchHistoryForItem(DetailItem.ImdbId, DetailItem.Name);
            var bestCandidate = LibraryService.SelectBestInitialCandidate(EligibleCandidates);
            var qualitySuffix = bestCandidate != null ? $" ({bestCandidate.QualityLabel})" : string.Empty;

            if (IsDetailSeries && SelectedEpisode != null)
            {
                if (history != null &&
                    !history.IsCompleted &&
                    history.Season == SelectedEpisode.Episode.Season &&
                    history.Episode == SelectedEpisode.Episode.Episode &&
                    history.PositionSeconds >= 3)
                {
                    return $"Resume {SelectedEpisode.CodeLabel} · {WatchHistoryEntry.FormatDurationSeconds(history.PositionSeconds)}{qualitySuffix}";
                }
                return $"Stream {SelectedEpisode.CodeLabel}{qualitySuffix}";
            }

            if (history != null && !history.IsCompleted && history.PositionSeconds >= 3)
                return $"Resume · {history.PositionFormatted}{qualitySuffix}";

            return (IsDetailSeries ? "Stream Episode" : "Stream Movie") + qualitySuffix;
        }
    }

    public LibraryViewModel(
        LibraryService libraryService,
        Func<StreamPlaybackContext, Task> onStartPlayback,
        Action<string, string> showToastInfo,
        Action<string, string> showToastError,
        Func<string, Task>? onSearchRawTorrents = null,
        Func<TorrentResult, Task>? onDownloadTorrent = null)
    {
        _libraryService = libraryService;
        _onStartPlayback = onStartPlayback;
        _onDownloadTorrent = onDownloadTorrent;
        _showToastInfo = showToastInfo;
        _showToastError = showToastError;
        _onSearchRawTorrents = onSearchRawTorrents;

        _libraryService.LibraryStateChanged += () => Dispatcher.UIThread.Post(RefreshSavedLists);
        RefreshSavedLists();
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        OnPropertyChanged(nameof(SearchModeTitle));
    }

    partial void OnActiveFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilterMovie));
        OnPropertyChanged(nameof(IsFilterSeries));
        ApplyFilterToAllCollections();
    }

    partial void OnIsSearchModeChanged(bool value)
    {
        OnPropertyChanged(nameof(HasSpotlight));
        OnPropertyChanged(nameof(ShowEmptySearchState));
        OnPropertyChanged(nameof(SearchModeTitle));
    }

    partial void OnSpotlightCardChanged(LibraryCardViewModel? value)
    {
        SpotlightGenres.Clear();
        if (value != null)
        {
            foreach (var g in value.Item.Genres.Take(3))
            {
                if (!string.IsNullOrWhiteSpace(g))
                    SpotlightGenres.Add(g);
            }
            SpotlightProceduralCover = value.ProceduralCover;
        }
        else
        {
            SpotlightProceduralCover = null;
        }

        OnPropertyChanged(nameof(HasSpotlight));
        OnPropertyChanged(nameof(HasSpotlightPosterFallback));
        OnPropertyChanged(nameof(SpotlightWatchlistIcon));
        OnPropertyChanged(nameof(SpotlightWatchlistLabel));
        _ = LoadSpotlightBackdropAsync(value);
    }

    partial void OnSpotlightBackdropBitmapChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasSpotlightBackdrop));
        OnPropertyChanged(nameof(HasSpotlightPosterFallback));
    }

    partial void OnIsSearchingCatalogChanged(bool value) => OnPropertyChanged(nameof(ShowEmptySearchState));
    partial void OnDetailPosterBitmapChanged(Bitmap? value)
    {
        if (value != null)
            IsDetailPosterUnavailable = false;
        OnPropertyChanged(nameof(HasDetailPoster));
        OnPropertyChanged(nameof(ShowDetailProceduralCover));
        OnPropertyChanged(nameof(ShowDetailPosterLoading));
    }

    partial void OnIsDetailPosterUnavailableChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDetailProceduralCover));
        OnPropertyChanged(nameof(ShowDetailPosterLoading));
    }

    partial void OnDetailProceduralCoverChanged(ProceduralCoverSpec? value) => OnPropertyChanged(nameof(ShowDetailProceduralCover));
    partial void OnDetailBackgroundBitmapChanged(Bitmap? value) => OnPropertyChanged(nameof(HasDetailBackground));

    partial void OnDetailItemChanged(LibraryItem? value)
    {
        DetailProceduralCover = value != null
            ? ProceduralCoverGenerator.Create(value.Name, value.ImdbId, value.Type)
            : null;
        OnPropertyChanged(nameof(IsDetailSeries));
        OnPropertyChanged(nameof(DetailWatchlistIcon));
        OnPropertyChanged(nameof(DetailPlayButtonText));
    }

    partial void OnIsResolvingTorrentsChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNoTorrentsFound));
        OnPropertyChanged(nameof(HasEligibleCandidates));
    }

    partial void OnSelectedSeasonChanged(int value)
    {
        RebuildSeasonEpisodes(value);
    }

    partial void OnSelectedEpisodeChanged(LibraryEpisodeRowViewModel? value)
    {
        foreach (var row in SeasonEpisodes)
            row.IsSelected = ReferenceEquals(row, value);

        OnPropertyChanged(nameof(DetailPlayButtonText));

        if (!_suppressSeasonAutoResolve && IsDetailOpen && DetailItem != null && value != null)
        {
            _ = TriggerResolveTorrentsAsync(DetailItem, value.Episode.Season, value.Episode.Episode);
        }
    }

    public async Task EnsureLoadedAsync()
    {
        if (HasLoadedOnce || IsLoading) return;
        await LoadCatalogAsync(forceRefresh: false);
    }

    [RelayCommand]
    private async Task RefreshCatalogAsync()
    {
        await LoadCatalogAsync(forceRefresh: true);
    }

    public async Task LoadCatalogAsync(bool forceRefresh = false)
    {
        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        _catalogCts = new CancellationTokenSource();
        var ct = _catalogCts.Token;

        IsLoading = true;
        StatusMessage = forceRefresh
            ? "Refreshing IMDb catalogs & personalized watchlists…"
            : "Building your personalized IMDb library…";

        try
        {
            RefreshSavedLists();
            var catalog = await _libraryService.BuildHomeCatalogAsync(forceRefresh, ct);
            if (ct.IsCancellationRequested) return;

            SearchShelfTitle = catalog.SearchShelfTitle;
            MoviesShelfTitle = catalog.MoviesShelfTitle;
            SeriesShelfTitle = catalog.SeriesShelfTitle;
            _activeMovieGenre = catalog.ActiveMovieGenre;
            _activeSeriesGenre = catalog.ActiveSeriesGenre;
            _moviesHasMore = true;
            _seriesHasMore = true;

            RebuildCardBucket(_allFromSearch, catalog.FromSearchHistory);
            RebuildCardBucket(_allMovies, catalog.RecommendedMovies);
            RebuildCardBucket(_allSeries, catalog.RecommendedSeries);

            HasLoadedOnce = true;
            ApplyFilterToAllCollections();
            StatusMessage = $"{_allFromSearch.Count + _allMovies.Count + _allSeries.Count} IMDb recommendations ready";
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not load full IMDb catalog: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task SearchCatalogAsync()
    {
        var q = (SearchQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(q))
        {
            ClearCatalogSearch();
            return;
        }

        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        _catalogCts = new CancellationTokenSource();
        var ct = _catalogCts.Token;

        IsSearchMode = true;
        IsSearchingCatalog = true;
        _searchHasMore = true;
        OnPropertyChanged(nameof(SearchModeTitle));

        try
        {
            var results = await _libraryService.SearchCatalogAsync(q, ct);
            if (ct.IsCancellationRequested) return;

            RebuildCardBucket(_allSearchResults, results);
            ApplyFilterToSearchCollection();
            _searchHasMore = results.Count > 0;
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            _showToastError("Catalog Search Failed", ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsSearchingCatalog = false;
        }
    }

    public async Task LoadMoreAsync()
    {
        if (IsLoading || IsLoadingMore || IsSearchingCatalog) return;

        if (IsSearchMode)
        {
            if (!_searchHasMore || string.IsNullOrWhiteSpace(SearchQuery)) return;
            IsLoadingMore = true;
            try
            {
                var targetType = IsFilterSeries ? "series" : "movie";
                var skip = FilteredSearchResults.Count;
                var more = await _libraryService.LoadCatalogPageAsync(targetType, genre: null, skip: skip, search: SearchQuery.Trim());
                var added = AppendUniqueCards(_allSearchResults, more);
                if (added == 0)
                    _searchHasMore = false;
                else
                    ApplyFilterToSearchCollection();
            }
            catch { }
            finally
            {
                IsLoadingMore = false;
            }
            return;
        }

        if (!HasLoadedOnce) return;

        var isSeries = IsFilterSeries;
        if (isSeries && !_seriesHasMore) return;
        if (!isSeries && !_moviesHasMore) return;

        IsLoadingMore = true;
        try
        {
            var bucket = isSeries ? _allSeries : _allMovies;
            var genre = isSeries ? _activeSeriesGenre : _activeMovieGenre;
            var skip = bucket.Count;

            var more = await _libraryService.LoadCatalogPageAsync(isSeries ? "series" : "movie", genre, skip);
            var added = AppendUniqueCards(bucket, more);

            // If genre-filtered feed ran dry, transition seamlessly into general top catalog
            if (added == 0 && !string.IsNullOrWhiteSpace(genre))
            {
                if (isSeries) _activeSeriesGenre = null;
                else _activeMovieGenre = null;

                more = await _libraryService.LoadCatalogPageAsync(isSeries ? "series" : "movie", genre: null, skip: 0);
                added = AppendUniqueCards(bucket, more);
            }

            if (added == 0)
            {
                if (isSeries) _seriesHasMore = false;
                else _moviesHasMore = false;
            }
            else
            {
                ApplyFilterToAllCollections();
            }
        }
        catch { }
        finally
        {
            IsLoadingMore = false;
        }
    }

    private int AppendUniqueCards(List<LibraryCardViewModel> bucket, IReadOnlyList<LibraryItem> incoming)
    {
        var existingIds = new HashSet<string>(
            bucket.Select(c => c.Item.ImdbId).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var item in incoming)
        {
            if (string.IsNullOrWhiteSpace(item.ImdbId) || !existingIds.Add(item.ImdbId))
                continue;

            _libraryService.AnnotateItem(item);
            var card = new LibraryCardViewModel(item);
            _ = LoadCardPosterAsync(item.Poster, bmp => card.PosterBitmap = bmp, () => card.IsPosterUnavailable = true);
            bucket.Add(card);
            added++;
        }
        return added;
    }

    [RelayCommand]
    private void ClearCatalogSearch()
    {
        SearchQuery = string.Empty;
        IsSearchMode = false;
        _allSearchResults.Clear();
        FilteredSearchResults.Clear();
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(ShowEmptySearchState));
    }

    [RelayCommand]
    private void SetFilter(string? filter)
    {
        ActiveFilter = string.Equals(filter, "Series", StringComparison.OrdinalIgnoreCase)
            ? "Series"
            : "Movie";
    }

    [RelayCommand]
    private void ToggleWatchlistCard(LibraryCardViewModel? card)
    {
        if (card == null) return;
        var saved = _libraryService.ToggleWatchlist(card.Item);
        _showToastInfo(saved ? "Added to Watchlist" : "Removed from Watchlist", card.Item.Name);
    }

    [RelayCommand]
    private void ToggleDetailWatchlist()
    {
        if (DetailItem == null) return;
        var saved = _libraryService.ToggleWatchlist(DetailItem);
        OnPropertyChanged(nameof(DetailWatchlistIcon));
        _showToastInfo(saved ? "Added to Watchlist" : "Removed from Watchlist", DetailItem.Name);
    }

    [RelayCommand]
    private void NextSpotlight()
    {
        if (_spotlightPool.Count <= 1) return;
        _spotlightIndex = (_spotlightIndex + 1) % _spotlightPool.Count;
        ApplyActiveSpotlight();
    }

    [RelayCommand]
    private void PrevSpotlight()
    {
        if (_spotlightPool.Count <= 1) return;
        _spotlightIndex = (_spotlightIndex - 1 + _spotlightPool.Count) % _spotlightPool.Count;
        ApplyActiveSpotlight();
    }

    [RelayCommand]
    private Task OpenSpotlightDetailsAsync()
    {
        return SpotlightCard == null ? Task.CompletedTask : OpenItemDetailsAsync(SpotlightCard);
    }

    [RelayCommand]
    private void ToggleSpotlightWatchlist()
    {
        if (SpotlightCard == null) return;
        var saved = _libraryService.ToggleWatchlist(SpotlightCard.Item);
        OnPropertyChanged(nameof(SpotlightWatchlistIcon));
        OnPropertyChanged(nameof(SpotlightWatchlistLabel));
        _showToastInfo(saved ? "Added to Watchlist" : "Removed from Watchlist", SpotlightCard.Item.Name);
    }

    [RelayCommand]
    private Task OpenItemDetailsAsync(LibraryCardViewModel? card)
    {
        if (card == null) return Task.CompletedTask;
        return OpenItemDetailsCoreAsync(card.Item, card.PosterBitmap, card.IsPosterUnavailable);
    }

    [RelayCommand]
    private Task OpenWatchHistoryDetailsAsync(WatchHistoryCardViewModel? entryCard)
    {
        if (entryCard == null) return Task.CompletedTask;
        var e = entryCard.Entry;
        var item = new LibraryItem
        {
            ImdbId = !string.IsNullOrWhiteSpace(e.ImdbId) ? e.ImdbId! : e.Key,
            Type = string.Equals(e.Type, "series", StringComparison.OrdinalIgnoreCase) ? "series" : "movie",
            Name = e.Title,
            Poster = e.Poster,
            Rating = e.Rating,
            Year = e.Year,
            Runtime = e.Runtime,
            Genres = e.Genres?.ToList() ?? new(),
            Description = e.Description
        };
        _libraryService.AnnotateItem(item);
        return OpenItemDetailsCoreAsync(item, entryCard.PosterBitmap, entryCard.IsPosterUnavailable);
    }

    [RelayCommand]
    private void CloseDetails()
    {
        _detailCts?.Cancel();
        _resolveCts?.Cancel();
        IsDetailOpen = false;
        DetailItem = null;
        DetailPosterBitmap = null;
        IsDetailPosterUnavailable = false;
        DetailBackgroundBitmap = null;
        AvailableSeasons.Clear();
        SeasonEpisodes.Clear();
        EligibleCandidates.Clear();
        SelectedEpisode = null;
        OnPropertyChanged(nameof(HasDetailSeasons));
        OnPropertyChanged(nameof(HasEligibleCandidates));
        OnPropertyChanged(nameof(ShowNoTorrentsFound));
    }

    [RelayCommand]
    private void SelectSeason(int season)
    {
        SelectedSeason = season;
    }

    [RelayCommand]
    private void SelectEpisodeRow(LibraryEpisodeRowViewModel? row)
    {
        if (row != null)
            SelectedEpisode = row;
    }

    [RelayCommand]
    private Task RefreshEligibleTorrentsAsync()
    {
        if (DetailItem == null) return Task.CompletedTask;
        var season = IsDetailSeries ? SelectedEpisode?.Episode.Season ?? SelectedSeason : (int?)null;
        var episode = IsDetailSeries ? SelectedEpisode?.Episode.Episode : (int?)null;
        return TriggerResolveTorrentsAsync(DetailItem, season, episode);
    }

    [RelayCommand]
    private async Task PlayFromDetailAsync()
    {
        if (DetailItem == null || IsStartingPlayback) return;

        if (_activeResolveTask != null && !_activeResolveTask.IsCompleted)
        {
            IsStartingPlayback = true;
            try
            {
                await _activeResolveTask;
            }
            catch { }
            finally
            {
                IsStartingPlayback = false;
            }
        }

        if (EligibleCandidates.Count == 0)
            await RefreshEligibleTorrentsAsync();

        var chosen = LibraryService.SelectBestInitialCandidate(EligibleCandidates);
        if (chosen == null)
        {
            _showToastError(
                "No Streamable Torrents Found",
                $"No healthy torrents matched \"{DetailItem.Name}\". Try searching manually with Search Torrents.");
            return;
        }

        await StartPlaybackForCandidateAsync(DetailItem, chosen);
    }

    [RelayCommand]
    private async Task PlayCandidateAsync(StreamQualityCandidate? candidate)
    {
        if (DetailItem == null || candidate == null || IsStartingPlayback) return;
        await StartPlaybackForCandidateAsync(DetailItem, candidate);
    }

    [RelayCommand]
    private async Task DownloadFromDetailAsync()
    {
        if (DetailItem == null || _onDownloadTorrent == null) return;

        if (_activeResolveTask != null && !_activeResolveTask.IsCompleted)
        {
            try { await _activeResolveTask; } catch { }
        }

        if (EligibleCandidates.Count == 0)
            await RefreshEligibleTorrentsAsync();

        var chosen = LibraryService.SelectBestInitialCandidate(EligibleCandidates);
        if (chosen == null)
        {
            _showToastError(
                "No Torrents Found",
                $"No downloadable torrents matched \"{DetailItem.Name}\". Try Search Raw Torrents.");
            return;
        }

        CloseDetails();
        await _onDownloadTorrent(chosen.Result);
    }

    [RelayCommand]
    private async Task DownloadCandidateAsync(StreamQualityCandidate? candidate)
    {
        if (candidate == null || _onDownloadTorrent == null) return;
        CloseDetails();
        await _onDownloadTorrent(candidate.Result);
    }

    [RelayCommand]
    private async Task ResumeWatchHistoryAsync(WatchHistoryCardViewModel? card)
    {
        if (card == null || IsStartingPlayback) return;
        var entry = card.Entry;
        var resumeSeconds = entry.IsCompleted ? 0 : Math.Max(0, entry.PositionSeconds);

        // If non-IMDb direct magnet stream with saved magnet URI, launch directly with resume position
        if (string.IsNullOrWhiteSpace(entry.ImdbId) && !string.IsNullOrWhiteSpace(entry.LastMagnetUri))
        {
            var directResult = new TorrentResult
            {
                Id = entry.Key,
                Title = !string.IsNullOrWhiteSpace(entry.LastTorrentTitle) ? entry.LastTorrentTitle! : entry.Title,
                Provider = "Saved",
                Magnet = entry.LastMagnetUri,
                Seeds = 10,
                HasUnknownSeeds = true,
                PreferredFileIndex = entry.PreferredFileIndex
            };
            var tier = MediaQualityHelper.ParseTier(directResult.Title);
            var candidate = new StreamQualityCandidate
            {
                Result = directResult,
                Tier = tier,
                QualityLabel = !string.IsNullOrWhiteSpace(entry.LastQualityLabel)
                    ? entry.LastQualityLabel!
                    : MediaQualityHelper.GetLabel(tier, directResult.Title),
                MagnetUri = entry.LastMagnetUri,
                PreferredFileIndex = entry.PreferredFileIndex
            };

            await _onStartPlayback(new StreamPlaybackContext
            {
                StreamKey = entry.Key,
                DisplayTitle = entry.Title,
                Season = entry.Season,
                Episode = entry.Episode,
                EpisodeTitle = entry.EpisodeTitle,
                ResumeAtSeconds = resumeSeconds,
                ActiveCandidate = candidate,
                RankedCandidates = [candidate]
            });
            return;
        }

        IsStartingPlayback = true;
        _showToastInfo("Loading Stream", $"Finding torrents for {entry.Title}…");
        try
        {
            var item = new LibraryItem
            {
                ImdbId = entry.ImdbId ?? entry.Key,
                Type = string.Equals(entry.Type, "series", StringComparison.OrdinalIgnoreCase) ? "series" : "movie",
                Name = entry.Title,
                Poster = entry.Poster,
                Rating = entry.Rating,
                Year = entry.Year
            };

            if (!string.IsNullOrWhiteSpace(entry.ImdbId) && entry.ImdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            {
                item = await _libraryService.GetItemDetailsAsync(item);
            }

            var targetSeason = entry.Season;
            var targetEpisode = entry.Episode;
            double effectiveResume = resumeSeconds;
            string? epTitle = entry.EpisodeTitle;

            if (string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase))
            {
                var pref = _libraryService.ResolvePreferredEpisodeForItem(item);
                if (pref.HasValue)
                {
                    targetSeason = pref.Value.Season;
                    targetEpisode = pref.Value.Episode;
                    effectiveResume = pref.Value.ResumeSeconds;
                }
                epTitle = item.Episodes
                    .FirstOrDefault(x => x.Season == targetSeason && x.Episode == targetEpisode)
                    ?.DisplayTitle ?? epTitle;
            }

            var (media, candidates) = await _libraryService.ResolveEligibleTorrentsAsync(item, targetSeason, targetEpisode);

            // Preserve last hash as highest/matching pick if present cleanly alongside full quality ladder
            StreamQualityCandidate? active = null;
            var lastHash = MediaQualityHelper.ExtractInfoHashKey(entry.LastMagnetUri);
            if (!string.IsNullOrWhiteSpace(lastHash))
            {
                active = candidates.FirstOrDefault(c =>
                    string.Equals(MediaQualityHelper.ExtractInfoHashKey(c.MagnetUri), lastHash, StringComparison.OrdinalIgnoreCase) &&
                    (c.Result.Seeds >= 2 || c.Result.HasUnknownSeeds));
            }
            active ??= LibraryService.SelectBestInitialCandidate(candidates);

            if (active == null && !string.IsNullOrWhiteSpace(entry.LastMagnetUri))
            {
                var fallbackRes = new TorrentResult
                {
                    Id = entry.Key,
                    Title = entry.LastTorrentTitle ?? entry.Title,
                    Provider = "Saved",
                    Magnet = entry.LastMagnetUri,
                    Seeds = 5,
                    HasUnknownSeeds = true,
                    PreferredFileIndex = entry.PreferredFileIndex
                };
                var tier = MediaQualityHelper.ParseTier(fallbackRes.Title);
                active = new StreamQualityCandidate
                {
                    Result = fallbackRes,
                    Tier = tier,
                    QualityLabel = entry.LastQualityLabel ?? MediaQualityHelper.GetLabel(tier, fallbackRes.Title),
                    MagnetUri = entry.LastMagnetUri,
                    PreferredFileIndex = entry.PreferredFileIndex
                };
                candidates.Insert(0, active);
            }

            if (active == null)
            {
                _showToastError("No Eligible Torrents", $"Could not find active torrents for {entry.Title}.");
                await OpenItemDetailsCoreAsync(item, card.PosterBitmap);
                return;
            }

            var epCode = targetSeason.HasValue && targetEpisode.HasValue ? $" · S{targetSeason.Value:00}E{targetEpisode.Value:00}" : string.Empty;
            var displayTitle = string.IsNullOrWhiteSpace(epTitle) ? $"{item.Name}{epCode}" : $"{item.Name}{epCode} — {epTitle}";

            await _onStartPlayback(new StreamPlaybackContext
            {
                StreamKey = LibraryService.MakeWatchKey(media.ImdbId, media.Type, targetSeason, targetEpisode, active.MagnetUri, item.Name),
                DisplayTitle = displayTitle,
                Media = media,
                LibraryItem = item,
                Season = targetSeason,
                Episode = targetEpisode,
                EpisodeTitle = epTitle,
                ResumeAtSeconds = effectiveResume,
                ActiveCandidate = active,
                RankedCandidates = candidates
            });
        }
        catch (Exception ex)
        {
            _showToastError("Resume Failed", ex.Message);
        }
        finally
        {
            IsStartingPlayback = false;
        }
    }

    [RelayCommand]
    private void RemoveWatchHistory(WatchHistoryCardViewModel? card)
    {
        if (card == null) return;
        _libraryService.RemoveWatchHistoryEntry(card.Entry.Key);
    }

    [RelayCommand]
    private async Task SearchRawTorrentsFromDetailAsync()
    {
        if (DetailItem == null || _onSearchRawTorrents == null) return;
        var q = IsDetailSeries && SelectedEpisode != null
            ? $"{DetailItem.Name} {SelectedEpisode.CodeLabel}"
            : DetailItem.Name;
        CloseDetails();
        await _onSearchRawTorrents(q);
    }

    private async Task OpenItemDetailsCoreAsync(LibraryItem baseItem, Bitmap? initialPoster, bool initialPosterUnavailable = false)
    {
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;

        _resolveCts?.Cancel();

        DetailItem = baseItem;
        DetailPosterBitmap = initialPoster;
        IsDetailPosterUnavailable = initialPoster == null && (initialPosterUnavailable || string.IsNullOrWhiteSpace(baseItem.Poster));
        DetailBackgroundBitmap = null;
        EligibleCandidates.Clear();
        AvailableSeasons.Clear();
        SeasonEpisodes.Clear();
        SelectedEpisode = null;
        TorrentResolutionStatus = "Fetching full IMDb details…";
        IsLoadingDetails = true;
        IsResolvingTorrents = true;
        IsDetailOpen = true;
        OnPropertyChanged(nameof(HasDetailSeasons));
        OnPropertyChanged(nameof(HasEligibleCandidates));
        OnPropertyChanged(nameof(ShowNoTorrentsFound));

        if (initialPoster == null && !initialPosterUnavailable && !string.IsNullOrWhiteSpace(baseItem.Poster))
        {
            _ = LoadDetailImagesAsync(baseItem.Poster, baseItem.Background, ct);
        }

        try
        {
            var detailed = await _libraryService.GetItemDetailsAsync(baseItem, ct);
            if (ct.IsCancellationRequested) return;

            DetailItem = detailed;
            if (DetailPosterBitmap == null && string.IsNullOrWhiteSpace(detailed.Poster))
                IsDetailPosterUnavailable = true;
            else
                _ = LoadDetailImagesAsync(
                    DetailPosterBitmap == null && (!initialPosterUnavailable || !string.Equals(detailed.Poster, baseItem.Poster, StringComparison.OrdinalIgnoreCase))
                        ? detailed.Poster
                        : null,
                    detailed.Background,
                    ct);

            int? initialSeason = null;
            int? initialEpisode = null;

            if (string.Equals(detailed.Type, "series", StringComparison.OrdinalIgnoreCase))
            {
                var seasons = detailed.Episodes
                    .Select(e => e.Season)
                    .Distinct()
                    .OrderBy(s => s == 0 ? int.MaxValue : s)
                    .ToList();

                foreach (var s in seasons)
                    AvailableSeasons.Add(s);

                var pref = _libraryService.ResolvePreferredEpisodeForItem(detailed);
                if (pref.HasValue)
                {
                    initialSeason = pref.Value.Season;
                    initialEpisode = pref.Value.Episode;
                }
                else if (seasons.Count > 0)
                {
                    initialSeason = seasons[0];
                }

                _suppressSeasonAutoResolve = true;
                try
                {
                    if (initialSeason.HasValue && seasons.Contains(initialSeason.Value))
                        SelectedSeason = initialSeason.Value;
                    else if (seasons.Count > 0)
                        SelectedSeason = seasons[0];

                    RebuildSeasonEpisodes(SelectedSeason);

                    var pickEp = initialEpisode.HasValue
                        ? SeasonEpisodes.FirstOrDefault(r => r.Episode.Episode == initialEpisode.Value)
                        : SeasonEpisodes.FirstOrDefault();
                    SelectedEpisode = pickEp ?? SeasonEpisodes.FirstOrDefault();
                    initialSeason = SelectedEpisode?.Episode.Season ?? (SelectedSeason > 0 ? SelectedSeason : 1);
                    initialEpisode = SelectedEpisode?.Episode.Episode ?? 1;
                }
                finally
                {
                    _suppressSeasonAutoResolve = false;
                }
            }

            OnPropertyChanged(nameof(HasDetailSeasons));
            OnPropertyChanged(nameof(DetailPlayButtonText));
            IsLoadingDetails = false;

            await TriggerResolveTorrentsAsync(detailed, initialSeason, initialEpisode);
        }
        catch (OperationCanceledException)
        {
            // Modal closed or switched
        }
        catch (Exception ex)
        {
            IsLoadingDetails = false;
            IsResolvingTorrents = false;
            TorrentResolutionStatus = $"Error loading details: {ex.Message}";
        }
    }

    private Task TriggerResolveTorrentsAsync(LibraryItem item, int? season, int? episode)
    {
        _resolveCts?.Cancel();
        _resolveCts?.Dispose();
        _resolveCts = new CancellationTokenSource();
        var ct = _resolveCts.Token;

        var task = ResolveTorrentsCoreAsync(item, season, episode, ct);
        _activeResolveTask = task;
        return task;
    }

    private async Task ResolveTorrentsCoreAsync(LibraryItem item, int? season, int? episode, CancellationToken ct)
    {
        IsResolvingTorrents = true;
        EligibleCandidates.Clear();
        OnPropertyChanged(nameof(HasEligibleCandidates));
        OnPropertyChanged(nameof(ShowNoTorrentsFound));
        OnPropertyChanged(nameof(DetailPlayButtonText));

        var scopeText = season.HasValue && episode.HasValue
            ? $"{item.Name} S{season.Value:00}E{episode.Value:00}"
            : item.Name;
        TorrentResolutionStatus = $"Scanning torrent providers for {scopeText}…";

        try
        {
            var (_, candidates) = await _libraryService.ResolveEligibleTorrentsAsync(item, season, episode, ct);
            if (ct.IsCancellationRequested) return;

            EligibleCandidates.Clear();
            foreach (var c in candidates)
                EligibleCandidates.Add(c);

            TorrentResolutionStatus = candidates.Count > 0
                ? $"Found {candidates.Count} torrent{(candidates.Count == 1 ? "" : "s")} sorted by highest seeders across all qualities & sizes"
                : $"No eligible torrents found for {scopeText}";
            OnPropertyChanged(nameof(HasEligibleCandidates));
            OnPropertyChanged(nameof(ShowNoTorrentsFound));
            OnPropertyChanged(nameof(DetailPlayButtonText));
        }
        catch (OperationCanceledException)
        {
            // Replaced by newer episode/detail selection
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                TorrentResolutionStatus = $"Torrent lookup failed: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsResolvingTorrents = false;
        }
    }

    private async Task StartPlaybackForCandidateAsync(LibraryItem item, StreamQualityCandidate chosen)
    {
        IsStartingPlayback = true;
        try
        {
            var isSeries = string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase);
            var season = isSeries ? (SelectedEpisode?.Episode.Season ?? (SelectedSeason > 0 ? SelectedSeason : 1)) : (int?)null;
            var episode = isSeries ? (SelectedEpisode?.Episode.Episode ?? 1) : (int?)null;
            var epTitle = isSeries ? SelectedEpisode?.Episode.DisplayTitle : null;

            double resumeSeconds = 0;
            var history = _libraryService.FindWatchHistoryForItem(item.ImdbId, item.Name);
            if (history != null && !history.IsCompleted && history.PositionSeconds >= 3)
            {
                if (!isSeries || (history.Season == season && history.Episode == episode))
                    resumeSeconds = history.PositionSeconds;
            }

            var epSuffix = season.HasValue && episode.HasValue ? $" · S{season.Value:00}E{episode.Value:00}" : string.Empty;
            var displayTitle = string.IsNullOrWhiteSpace(epTitle)
                ? $"{item.Name}{epSuffix}"
                : $"{item.Name}{epSuffix} — {epTitle}";

            var context = new StreamPlaybackContext
            {
                StreamKey = LibraryService.MakeWatchKey(item.ImdbId, item.Type, season, episode, chosen.MagnetUri, item.Name),
                DisplayTitle = displayTitle,
                Media = item.ToMediaMetadata(),
                LibraryItem = item,
                Season = season,
                Episode = episode,
                EpisodeTitle = epTitle,
                ResumeAtSeconds = resumeSeconds,
                ActiveCandidate = chosen,
                RankedCandidates = EligibleCandidates.ToList()
            };

            CloseDetails();
            await _onStartPlayback(context);
        }
        finally
        {
            IsStartingPlayback = false;
        }
    }

    private void RebuildSeasonEpisodes(int season)
    {
        SeasonEpisodes.Clear();
        if (DetailItem == null) return;

        var history = _libraryService.FindWatchHistoryForItem(DetailItem.ImdbId, DetailItem.Name);
        foreach (var ep in DetailItem.Episodes.Where(e => e.Season == season))
        {
            var isCurrent = history != null && history.Season == ep.Season && history.Episode == ep.Episode;
            SeasonEpisodes.Add(new LibraryEpisodeRowViewModel(ep)
            {
                IsWatchedOrCurrent = isCurrent
            });
        }
    }

    private async Task LoadDetailImagesAsync(string? posterUrl, string? bgUrl, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(posterUrl))
        {
            var bmp = await PosterImageCache.LoadBitmapAsync(posterUrl, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (bmp != null)
                        DetailPosterBitmap = bmp;
                    else
                        IsDetailPosterUnavailable = true;
                });
            }
        }
        if (!string.IsNullOrWhiteSpace(bgUrl))
        {
            var bgBmp = await PosterImageCache.LoadBitmapAsync(bgUrl, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && bgBmp != null)
                Dispatcher.UIThread.Post(() => DetailBackgroundBitmap = bgBmp);
        }
    }

    public void RefreshSavedLists()
    {
        // Preserve already-decoded poster bitmaps when refreshing watch history / watchlist live
        var existingPosters = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in ContinueWatching)
            if (c.PosterBitmap != null && !string.IsNullOrWhiteSpace(c.Entry.Poster))
                existingPosters[c.Entry.Poster!] = c.PosterBitmap;
        foreach (var list in new[] { _allWatchlist, _allFromSearch, _allMovies, _allSeries, _allSearchResults })
            foreach (var c in list)
                if (c.PosterBitmap != null && !string.IsNullOrWhiteSpace(c.Item.Poster))
                    existingPosters[c.Item.Poster!] = c.PosterBitmap;

        var knownByImdb = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);
        var knownByName = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in new[] { _allWatchlist, _allFromSearch, _allMovies, _allSeries, _allSearchResults })
        {
            foreach (var c in list)
            {
                if (!string.IsNullOrWhiteSpace(c.Item.ImdbId))
                    knownByImdb.TryAdd(c.Item.ImdbId, c.Item);
                if (!string.IsNullOrWhiteSpace(c.Item.Name))
                    knownByName.TryAdd(c.Item.Name, c.Item);
            }
        }

        ContinueWatching.Clear();
        foreach (var entry in _libraryService.GetRecentlyWatched())
        {
            LibraryItem? known = null;
            if (!string.IsNullOrWhiteSpace(entry.ImdbId))
                knownByImdb.TryGetValue(entry.ImdbId!, out known);
            if (known == null && !string.IsNullOrWhiteSpace(entry.Title))
                knownByName.TryGetValue(entry.Title, out known);

            if (known != null)
            {
                entry.Poster ??= known.Poster;
                entry.Rating ??= known.Rating;
                entry.Year ??= known.Year;
                entry.Runtime ??= known.Runtime;
                if (entry.Genres.Count == 0 && known.Genres.Count > 0)
                    entry.Genres = known.Genres.ToList();
                entry.Description ??= known.Description;
            }

            var vm = new WatchHistoryCardViewModel(entry);
            if (!string.IsNullOrWhiteSpace(entry.Poster) && existingPosters.TryGetValue(entry.Poster!, out var cached))
                vm.PosterBitmap = cached;
            else
                _ = LoadCardPosterAsync(entry.Poster, bmp => vm.PosterBitmap = bmp, () => vm.IsPosterUnavailable = true);
            ContinueWatching.Add(vm);
        }

        var watchlist = _libraryService.GetWatchlist();
        RebuildCardBucket(_allWatchlist, watchlist, existingPosters);

        foreach (var card in _allFromSearch.Concat(_allMovies).Concat(_allSeries).Concat(_allSearchResults))
            _libraryService.AnnotateItem(card.Item);

        if (DetailItem != null)
        {
            _libraryService.AnnotateItem(DetailItem);
            OnPropertyChanged(nameof(DetailWatchlistIcon));
            OnPropertyChanged(nameof(DetailPlayButtonText));
        }

        ApplyFilterToAllCollections();
        OnPropertyChanged(nameof(ContinueWatchingCount));
        OnPropertyChanged(nameof(HasContinueWatching));
        OnPropertyChanged(nameof(HasAnyHomeContent));
        OnPropertyChanged(nameof(SpotlightWatchlistIcon));
        OnPropertyChanged(nameof(SpotlightWatchlistLabel));
    }

    private void RebuildCardBucket(
        List<LibraryCardViewModel> target,
        IReadOnlyList<LibraryItem> source,
        Dictionary<string, Bitmap>? reusedPosters = null)
    {
        if (reusedPosters == null)
        {
            reusedPosters = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in target)
                if (existing.PosterBitmap != null && !string.IsNullOrWhiteSpace(existing.Item.Poster))
                    reusedPosters[existing.Item.Poster!] = existing.PosterBitmap;
        }

        target.Clear();
        foreach (var item in source)
        {
            _libraryService.AnnotateItem(item);
            var card = new LibraryCardViewModel(item);
            if (!string.IsNullOrWhiteSpace(item.Poster) && reusedPosters.TryGetValue(item.Poster!, out var cached))
                card.PosterBitmap = cached;
            else
                _ = LoadCardPosterAsync(item.Poster, bmp => card.PosterBitmap = bmp, () => card.IsPosterUnavailable = true);
            target.Add(card);
        }
    }

    private static async Task LoadCardPosterAsync(string? url, Action<Bitmap?> assign, Action? markUnavailable = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            markUnavailable?.Invoke();
            return;
        }

        var bmp = await PosterImageCache.LoadBitmapAsync(url).ConfigureAwait(false);
        if (bmp != null)
            Dispatcher.UIThread.Post(() => assign(bmp));
        else if (markUnavailable != null)
            Dispatcher.UIThread.Post(markUnavailable);
    }

    private void ApplyFilterToAllCollections()
    {
        SyncFiltered(FilteredWatchlistCards, _allWatchlist);
        SyncFiltered(FilteredFromSearchCards, _allFromSearch);
        SyncFiltered(FilteredMovieCards, _allMovies);
        SyncFiltered(FilteredSeriesCards, _allSeries);
        ApplyFilterToSearchCollection();
        RebuildSpotlightPool();

        OnPropertyChanged(nameof(WatchlistCount));
        OnPropertyChanged(nameof(FromSearchCount));
        OnPropertyChanged(nameof(MoviesCount));
        OnPropertyChanged(nameof(SeriesCount));
        OnPropertyChanged(nameof(HasWatchlist));
        OnPropertyChanged(nameof(HasFromSearchCards));
        OnPropertyChanged(nameof(HasMovieCards));
        OnPropertyChanged(nameof(HasSeriesCards));
        OnPropertyChanged(nameof(HasAnyHomeContent));
    }

    private void RebuildSpotlightPool()
    {
        var previousId = SpotlightCard?.Item.ImdbId;
        _spotlightPool.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var preferred = FilteredFromSearchCards.Concat(IsFilterSeries ? FilteredSeriesCards : FilteredMovieCards);
        foreach (var card in preferred)
        {
            if (string.IsNullOrWhiteSpace(card.Item.ImdbId) || !seen.Add(card.Item.ImdbId))
                continue;
            _spotlightPool.Add(card);
            if (_spotlightPool.Count >= 6) break;
        }

        if (_spotlightPool.Count == 0)
        {
            _spotlightIndex = 0;
            SpotlightCard = null;
            SpotlightPositionLabel = string.Empty;
        }
        else
        {
            var prevIdx = !string.IsNullOrWhiteSpace(previousId)
                ? _spotlightPool.FindIndex(c => string.Equals(c.Item.ImdbId, previousId, StringComparison.OrdinalIgnoreCase))
                : -1;
            _spotlightIndex = prevIdx >= 0 ? prevIdx : 0;
            ApplyActiveSpotlight();
        }

        OnPropertyChanged(nameof(HasMultipleSpotlights));
        OnPropertyChanged(nameof(HasSpotlight));
    }

    private void ApplyActiveSpotlight()
    {
        if (_spotlightPool.Count == 0)
        {
            SpotlightCard = null;
            SpotlightPositionLabel = string.Empty;
            return;
        }

        _spotlightIndex = Math.Clamp(_spotlightIndex, 0, _spotlightPool.Count - 1);
        SpotlightCard = _spotlightPool[_spotlightIndex];
        SpotlightPositionLabel = $"{_spotlightIndex + 1} / {_spotlightPool.Count}";
    }

    private async Task LoadSpotlightBackdropAsync(LibraryCardViewModel? card)
    {
        _spotlightCts?.Cancel();
        _spotlightCts?.Dispose();
        _spotlightCts = new CancellationTokenSource();
        var ct = _spotlightCts.Token;

        SpotlightBackdropBitmap = null;
        if (card == null) return;

        var bgUrl = card.Item.Background;
        if (!string.IsNullOrWhiteSpace(bgUrl))
        {
            var bmp = await PosterImageCache.LoadBitmapAsync(bgUrl, ct, maxDecodeWidth: 1280).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && bmp != null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ct.IsCancellationRequested)
                        SpotlightBackdropBitmap = bmp;
                });
                return;
            }
        }

        // Fallback: if background missing/failed and item has a poster URL, use it softly as backdrop
        if (!string.IsNullOrWhiteSpace(card.Item.Poster) && card.PosterBitmap == null)
        {
            var pBmp = await PosterImageCache.LoadBitmapAsync(card.Item.Poster, ct, maxDecodeWidth: 480).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && pBmp != null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ct.IsCancellationRequested && SpotlightCard == card)
                        SpotlightBackdropBitmap = pBmp;
                });
            }
        }
    }

    private void ApplyFilterToSearchCollection()
    {
        SyncFiltered(FilteredSearchResults, _allSearchResults);
        OnPropertyChanged(nameof(SearchResultsCount));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(ShowEmptySearchState));
    }

    private void SyncFiltered(ObservableCollection<LibraryCardViewModel> dest, List<LibraryCardViewModel> source)
    {
        dest.Clear();
        foreach (var card in source)
        {
            if (MatchesActiveFilter(card.Item))
                dest.Add(card);
        }
    }

    private bool MatchesActiveFilter(LibraryItem item)
    {
        if (IsFilterSeries) return string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase);
        return !string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase);
    }
}
