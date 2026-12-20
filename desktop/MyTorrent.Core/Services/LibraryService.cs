using System.Text.RegularExpressions;
using MyTorrent.Models;

namespace MyTorrent.Services;

public sealed record LibraryHomeCatalog(
    List<LibraryItem> FromSearchHistory,
    List<LibraryItem> RecommendedMovies,
    List<LibraryItem> RecommendedSeries,
    string SearchShelfTitle,
    string MoviesShelfTitle,
    string SeriesShelfTitle,
    string? ActiveMovieGenre = null,
    string? ActiveSeriesGenre = null);

/// <summary>
/// Powers the Stremio-like IMDb Library ecosystem:
/// - Personalized watchlists &amp; recommendations derived from search &amp; watch history via Cinemeta
/// - Watchlist &amp; Recently Watched (Continue Watching) persistence with resume timestamps
/// - Eligible torrent discovery &amp; quality-tier ranking across configured providers
/// </summary>
public sealed partial class LibraryService
{
    private const int MaxWatchHistory = 60;
    private const int MaxSearchMediaHistory = 25;
    private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(10);

    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly SearchService _searchService;
    private readonly object _stateLock = new();

    private LibraryHomeCatalog? _cachedHomeCatalog;
    private DateTimeOffset _cachedHomeExpiresAt;
    private string _cachedHomeSignature = string.Empty;

    public event Action? LibraryStateChanged;

    public LibraryService(SettingsService settingsService, AppSettings settings, SearchService searchService)
    {
        _settingsService = settingsService;
        _settings = settings;
        _searchService = searchService;
    }

    public static string MakeWatchKey(
        string? imdbId,
        string type,
        int? season = null,
        int? episode = null,
        string? magnetUri = null,
        string? titleFallback = null)
    {
        if (!string.IsNullOrWhiteSpace(imdbId))
        {
            if (string.Equals(type, "series", StringComparison.OrdinalIgnoreCase))
                return $"series:{imdbId.Trim().ToLowerInvariant()}";
            return $"movie:{imdbId.Trim().ToLowerInvariant()}";
        }

        var hash = MediaQualityHelper.ExtractInfoHashKey(magnetUri);
        if (!string.IsNullOrWhiteSpace(hash))
            return $"btih:{hash}";

        var clean = Regex.Replace((titleFallback ?? "stream").ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        return string.IsNullOrWhiteSpace(clean) ? "stream:unknown" : $"title:{clean}";
    }

    public IReadOnlyList<WatchHistoryEntry> GetRecentlyWatched()
    {
        lock (_stateLock)
        {
            return _settings.LibraryWatched
                .OrderByDescending(w => w.LastWatchedUtc)
                .ToList();
        }
    }

    public IReadOnlyList<LibraryItem> GetWatchlist()
    {
        lock (_stateLock)
        {
            return _settings.Watchlist
                .Select(CloneAndAnnotateLocked)
                .ToList();
        }
    }

    public bool IsInWatchlist(string? imdbId, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(imdbId) && string.IsNullOrWhiteSpace(title))
            return false;

        lock (_stateLock)
        {
            return _settings.Watchlist.Any(w => MatchesIdentity(w, imdbId, title));
        }
    }

    public bool ToggleWatchlist(LibraryItem item)
    {
        bool nowSaved;
        lock (_stateLock)
        {
            var existingIdx = _settings.Watchlist.FindIndex(w => MatchesIdentity(w, item.ImdbId, item.Name));
            if (existingIdx >= 0)
            {
                _settings.Watchlist.RemoveAt(existingIdx);
                nowSaved = false;
            }
            else
            {
                _settings.Watchlist.Insert(0, new LibraryItem
                {
                    ImdbId = item.ImdbId,
                    Type = item.Type,
                    Name = item.Name,
                    Poster = item.Poster,
                    Background = item.Background,
                    Rating = item.Rating,
                    Year = item.Year,
                    Runtime = item.Runtime,
                    Genres = item.Genres.ToList(),
                    Director = item.Director?.ToList(),
                    Cast = item.Cast?.ToList(),
                    Description = item.Description,
                    Country = item.Country,
                    Awards = item.Awards,
                    EpisodesCount = item.EpisodesCount,
                    SeasonsCount = item.SeasonsCount,
                    SourceReason = item.SourceReason
                });
                nowSaved = true;
            }

            item.IsInWatchlist = nowSaved;
            _settingsService.Save(_settings);
        }

        LibraryStateChanged?.Invoke();
        return nowSaved;
    }

    public bool ToggleWatchlistFromMedia(MediaMetadata media, string? sourceReason = null)
    {
        var item = LibraryItem.FromMediaMetadata(media, sourceReason);
        return ToggleWatchlist(item);
    }

    public void RecordSearchMedia(string query, MediaMetadata? media)
    {
        var trimmedQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedQuery) || media == null || string.IsNullOrWhiteSpace(media.Name))
            return;

        lock (_stateLock)
        {
            _settings.SearchMediaHistory.RemoveAll(e =>
                (!string.IsNullOrWhiteSpace(media.ImdbId) && string.Equals(e.ImdbId, media.ImdbId, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(e.Name, media.Name, StringComparison.OrdinalIgnoreCase));

            _settings.SearchMediaHistory.Insert(0, new RecentSearchMediaEntry
            {
                Query = trimmedQuery,
                ImdbId = media.ImdbId,
                Type = media.Type,
                Name = media.Name,
                Poster = media.Poster,
                Rating = media.Rating,
                Year = media.Year,
                Runtime = media.Runtime,
                Genres = media.Genres?.ToList() ?? new(),
                Description = media.Description,
                SearchedAtUtc = DateTimeOffset.UtcNow
            });

            while (_settings.SearchMediaHistory.Count > MaxSearchMediaHistory)
                _settings.SearchMediaHistory.RemoveAt(_settings.SearchMediaHistory.Count - 1);

            _cachedHomeCatalog = null;
            _settingsService.Save(_settings);
        }

        LibraryStateChanged?.Invoke();
    }

    public WatchHistoryEntry? FindWatchHistoryForItem(string? imdbId, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(imdbId) && string.IsNullOrWhiteSpace(title))
            return null;

        lock (_stateLock)
        {
            return _settings.LibraryWatched.FirstOrDefault(w =>
                (!string.IsNullOrWhiteSpace(imdbId) && string.Equals(w.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(title) && string.Equals(w.Title, title, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public WatchHistoryEntry RecordWatchProgress(WatchHistoryEntry update, bool flush = true)
    {
        WatchHistoryEntry stored;
        lock (_stateLock)
        {
            var existing = _settings.LibraryWatched.FirstOrDefault(w =>
                string.Equals(w.Key, update.Key, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(update.ImdbId) && string.Equals(w.ImdbId, update.ImdbId, StringComparison.OrdinalIgnoreCase)));

            if (existing == null)
            {
                stored = new WatchHistoryEntry
                {
                    Key = update.Key,
                    ImdbId = update.ImdbId,
                    Type = update.Type,
                    Title = update.Title,
                    EpisodeTitle = update.EpisodeTitle,
                    Season = update.Season,
                    Episode = update.Episode,
                    Poster = update.Poster,
                    Rating = update.Rating,
                    Year = update.Year,
                    Runtime = update.Runtime,
                    Genres = update.Genres?.ToList() ?? new(),
                    Description = update.Description,
                    PositionSeconds = Math.Max(0, update.PositionSeconds),
                    DurationSeconds = Math.Max(0, update.DurationSeconds),
                    LastWatchedUtc = DateTimeOffset.UtcNow,
                    LastMagnetUri = update.LastMagnetUri,
                    LastTorrentTitle = update.LastTorrentTitle,
                    LastQualityLabel = update.LastQualityLabel,
                    PreferredFileIndex = update.PreferredFileIndex
                };
                stored.IsCompleted = ComputeIsCompleted(stored.PositionSeconds, stored.DurationSeconds);
                _settings.LibraryWatched.Insert(0, stored);
            }
            else
            {
                existing.Key = string.IsNullOrWhiteSpace(update.Key) ? existing.Key : update.Key;
                if (!string.IsNullOrWhiteSpace(update.ImdbId)) existing.ImdbId = update.ImdbId;
                if (!string.IsNullOrWhiteSpace(update.Title)) existing.Title = update.Title;
                if (!string.IsNullOrWhiteSpace(update.Type)) existing.Type = update.Type;
                if (!string.IsNullOrWhiteSpace(update.Poster)) existing.Poster = update.Poster;
                if (!string.IsNullOrWhiteSpace(update.Rating)) existing.Rating = update.Rating;
                if (!string.IsNullOrWhiteSpace(update.Year)) existing.Year = update.Year;
                if (!string.IsNullOrWhiteSpace(update.Runtime)) existing.Runtime = update.Runtime;
                if (update.Genres is { Count: > 0 }) existing.Genres = update.Genres.ToList();
                if (!string.IsNullOrWhiteSpace(update.Description)) existing.Description = update.Description;
                existing.EpisodeTitle = update.EpisodeTitle ?? existing.EpisodeTitle;
                existing.Season = update.Season ?? existing.Season;
                existing.Episode = update.Episode ?? existing.Episode;
                existing.PositionSeconds = Math.Max(0, update.PositionSeconds);
                if (update.DurationSeconds > 1)
                    existing.DurationSeconds = update.DurationSeconds;
                existing.LastWatchedUtc = DateTimeOffset.UtcNow;
                if (!string.IsNullOrWhiteSpace(update.LastMagnetUri))
                    existing.LastMagnetUri = update.LastMagnetUri;
                if (!string.IsNullOrWhiteSpace(update.LastTorrentTitle))
                    existing.LastTorrentTitle = update.LastTorrentTitle;
                if (!string.IsNullOrWhiteSpace(update.LastQualityLabel))
                    existing.LastQualityLabel = update.LastQualityLabel;
                if (update.PreferredFileIndex.HasValue)
                    existing.PreferredFileIndex = update.PreferredFileIndex;

                existing.IsCompleted = ComputeIsCompleted(existing.PositionSeconds, existing.DurationSeconds);
                stored = existing;

                _settings.LibraryWatched.Remove(existing);
                _settings.LibraryWatched.Insert(0, existing);
            }

            while (_settings.LibraryWatched.Count > MaxWatchHistory)
                _settings.LibraryWatched.RemoveAt(_settings.LibraryWatched.Count - 1);

            if (flush)
                _settingsService.Save(_settings);
        }

        LibraryStateChanged?.Invoke();
        return stored;
    }

    public void RemoveWatchHistoryEntry(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_stateLock)
        {
            var removed = _settings.LibraryWatched.RemoveAll(w => string.Equals(w.Key, key, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
                _settingsService.Save(_settings);
        }

        LibraryStateChanged?.Invoke();
    }

    public void AnnotateItem(LibraryItem item)
    {
        lock (_stateLock)
        {
            ApplyAnnotationsLocked(item);
        }
    }

    public (int Season, int Episode, double ResumeSeconds)? ResolvePreferredEpisodeForItem(LibraryItem item)
    {
        if (!string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase))
            return null;

        var history = FindWatchHistoryForItem(item.ImdbId, item.Name);
        if (history is { Season: > 0, Episode: > 0 })
        {
            if (!history.IsCompleted)
                return (history.Season.Value, history.Episode.Value, history.PositionSeconds);

            var next = FindNextEpisode(item.Episodes, history.Season.Value, history.Episode.Value);
            if (next != null)
                return (next.Season, next.Episode, 0);

            return (history.Season.Value, history.Episode.Value, 0);
        }

        var firstRegular = item.Episodes.FirstOrDefault(e => e.Season > 0) ?? item.Episodes.FirstOrDefault();
        return firstRegular != null ? (firstRegular.Season, firstRegular.Episode, 0) : (1, 1, 0);
    }

    public static LibraryEpisodeInfo? FindNextEpisode(IReadOnlyList<LibraryEpisodeInfo> episodes, int season, int episode)
    {
        if (episodes.Count == 0) return null;
        for (var i = 0; i < episodes.Count; i++)
        {
            if (episodes[i].Season == season && episodes[i].Episode == episode && i + 1 < episodes.Count)
                return episodes[i + 1];
        }
        return null;
    }

    public async Task<LibraryHomeCatalog> BuildHomeCatalogAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        List<string> recentTerms;
        List<RecentSearchMediaEntry> searchMedia;
        List<WatchHistoryEntry> watched;

        lock (_stateLock)
        {
            recentTerms = _settings.RecentSearches.Take(6).ToList();
            searchMedia = _settings.SearchMediaHistory.ToList();
            watched = _settings.LibraryWatched.Take(10).ToList();
        }

        var signature = $"{string.Join("|", recentTerms)}::{string.Join("|", searchMedia.Select(s => s.ImdbId ?? s.Name))}";
        if (!forceRefresh &&
            _cachedHomeCatalog != null &&
            _cachedHomeExpiresAt > DateTimeOffset.UtcNow &&
            string.Equals(_cachedHomeSignature, signature, StringComparison.Ordinal))
        {
            lock (_stateLock)
            {
                foreach (var item in _cachedHomeCatalog.FromSearchHistory) ApplyAnnotationsLocked(item);
                foreach (var item in _cachedHomeCatalog.RecommendedMovies) ApplyAnnotationsLocked(item);
                foreach (var item in _cachedHomeCatalog.RecommendedSeries) ApplyAnnotationsLocked(item);
            }
            return _cachedHomeCatalog;
        }

        // Backfill up to 3 recent search terms that haven't been matched to IMDb media yet
        var unresolvedQueries = recentTerms
            .Where(q => !NonMediaTermRegex().IsMatch(q))
            .Where(q => !searchMedia.Any(m => string.Equals(m.Query, q, StringComparison.OrdinalIgnoreCase)))
            .Take(3)
            .ToList();

        if (unresolvedQueries.Count > 0)
        {
            var resolvedTasks = unresolvedQueries.Select(async q =>
            {
                var hits = await SearchCatalogAsync(q, ct).ConfigureAwait(false);
                var best = hits.FirstOrDefault(h => SearchService.IsAcceptableMediaMatch(h.Name, q)) ?? hits.FirstOrDefault();
                return (Query: q, Item: best);
            }).ToArray();

            var settled = await Task.WhenAll(resolvedTasks).ConfigureAwait(false);
            foreach (var entry in settled)
            {
                if (entry.Item == null) continue;
                var full = await _searchService.FetchFullCinemetaItemAsync(entry.Item.Type, entry.Item.ImdbId, ct: ct).ConfigureAwait(false)
                           ?? entry.Item;
                RecordSearchMedia(entry.Query, full.ToMediaMetadata());
            }

            lock (_stateLock)
            {
                searchMedia = _settings.SearchMediaHistory.ToList();
            }
        }

        var fromSearchShelf = new List<LibraryItem>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in searchMedia.Take(4))
        {
            if (string.IsNullOrWhiteSpace(entry.Name)) continue;
            var id = !string.IsNullOrWhiteSpace(entry.ImdbId) ? entry.ImdbId! : $"name:{entry.Name}";
            if (!seenIds.Add(id)) continue;

            fromSearchShelf.Add(new LibraryItem
            {
                ImdbId = id,
                Type = entry.Type,
                Name = entry.Name,
                Poster = entry.Poster,
                Rating = entry.Rating,
                Year = entry.Year,
                Runtime = entry.Runtime,
                Genres = entry.Genres?.ToList() ?? new(),
                Description = entry.Description,
                SourceReason = $"Searched \"{entry.Query}\""
            });
        }

        // Genre preferences inferred from SearchMediaHistory & Watched history
        var genreScores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var movieGenres = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var seriesGenres = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < searchMedia.Count; i++)
        {
            var weight = Math.Max(1, 6 - i);
            foreach (var g in searchMedia[i].Genres ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(g)) continue;
                genreScores[g] = genreScores.GetValueOrDefault(g) + weight;
                if (string.Equals(searchMedia[i].Type, "series", StringComparison.OrdinalIgnoreCase))
                    seriesGenres[g] = seriesGenres.GetValueOrDefault(g) + weight;
                else
                    movieGenres[g] = movieGenres.GetValueOrDefault(g) + weight;
            }
        }

        var topGenre = genreScores.OrderByDescending(k => k.Value).Select(k => k.Key).FirstOrDefault();
        var topMovieGenre = movieGenres.OrderByDescending(k => k.Value).Select(k => k.Key).FirstOrDefault()
                            ?? topGenre;
        var topSeriesGenre = seriesGenres.OrderByDescending(k => k.Value).Select(k => k.Key).FirstOrDefault()
                             ?? topGenre;

        // Fetch search-based recommendations linearly for BOTH Movies and Series so switching
        // between Movies and Series always shows symmetrical sections.
        var relatedTasks = new List<Task<List<LibraryItem>>>();
        foreach (var seed in searchMedia.Take(2))
        {
            var seedGenre = seed.Genres?.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g));
            if (seedGenre != null)
            {
                var reason = $"Because you searched {seed.Name}";
                relatedTasks.Add(_searchService.FetchCinemetaCatalogAsync(seed.Type, genre: seedGenre, sourceReason: reason, ct: ct));
                var altType = string.Equals(seed.Type, "series", StringComparison.OrdinalIgnoreCase) ? "movie" : "series";
                relatedTasks.Add(_searchService.FetchCinemetaCatalogAsync(altType, genre: seedGenre, sourceReason: reason, ct: ct));
            }
        }

        var movieCatalogTask = _searchService.FetchCinemetaCatalogAsync(
            "movie",
            genre: topMovieGenre,
            sourceReason: topMovieGenre != null ? $"Recommended · {topMovieGenre}" : "Popular Movies · IMDb",
            ct: ct);

        var seriesCatalogTask = _searchService.FetchCinemetaCatalogAsync(
            "series",
            genre: topSeriesGenre,
            sourceReason: topSeriesGenre != null ? $"Recommended · {topSeriesGenre}" : "Popular Series · IMDb",
            ct: ct);

        await Task.WhenAll(relatedTasks.Concat([movieCatalogTask, seriesCatalogTask])).ConfigureAwait(false);

        var movieFromSearchCount = fromSearchShelf.Count(x => !string.Equals(x.Type, "series", StringComparison.OrdinalIgnoreCase));
        var seriesFromSearchCount = fromSearchShelf.Count(x => string.Equals(x.Type, "series", StringComparison.OrdinalIgnoreCase));

        foreach (var relTask in relatedTasks)
        {
            foreach (var item in relTask.Result)
            {
                var isSeries = string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase);
                if (isSeries && seriesFromSearchCount >= 12) continue;
                if (!isSeries && movieFromSearchCount >= 12) continue;

                if (seenIds.Add(item.ImdbId))
                {
                    fromSearchShelf.Add(item);
                    if (isSeries) seriesFromSearchCount++;
                    else movieFromSearchCount++;
                }
            }
        }

        var recMovies = movieCatalogTask.Result.Take(24).ToList();
        var recSeries = seriesCatalogTask.Result.Take(24).ToList();

        var searchShelfTitle = searchMedia.Count > 0
            ? "Recommended Based on Your Searches"
            : "Featured Picks · IMDb";
        if (movieFromSearchCount == 0)
        {
            foreach (var m in recMovies.Take(12))
            {
                if (seenIds.Add(m.ImdbId))
                    fromSearchShelf.Add(m);
            }
        }
        if (seriesFromSearchCount == 0)
        {
            foreach (var s in recSeries.Take(12))
            {
                if (seenIds.Add(s.ImdbId))
                    fromSearchShelf.Add(s);
            }
        }

        lock (_stateLock)
        {
            foreach (var item in fromSearchShelf) ApplyAnnotationsLocked(item);
            foreach (var item in recMovies) ApplyAnnotationsLocked(item);
            foreach (var item in recSeries) ApplyAnnotationsLocked(item);
        }

        var catalog = new LibraryHomeCatalog(
            FromSearchHistory: fromSearchShelf,
            RecommendedMovies: recMovies,
            RecommendedSeries: recSeries,
            SearchShelfTitle: searchShelfTitle,
            MoviesShelfTitle: topMovieGenre != null ? $"Recommended Movies · {topMovieGenre}" : "Recommended Movies",
            SeriesShelfTitle: topSeriesGenre != null ? $"Recommended Series · {topSeriesGenre}" : "Recommended Series",
            ActiveMovieGenre: topMovieGenre,
            ActiveSeriesGenre: topSeriesGenre);

        _cachedHomeCatalog = catalog;
        _cachedHomeSignature = signature;
        _cachedHomeExpiresAt = DateTimeOffset.UtcNow.Add(CatalogCacheTtl);
        return catalog;
    }

    public async Task<List<LibraryItem>> LoadCatalogPageAsync(
        string type,
        string? genre,
        int skip,
        string? search = null,
        CancellationToken ct = default)
    {
        var items = await _searchService.FetchCinemetaCatalogAsync(
            type,
            genre: string.IsNullOrWhiteSpace(search) ? genre : null,
            search: search,
            sourceReason: null,
            ct: ct,
            skip: skip).ConfigureAwait(false);

        lock (_stateLock)
        {
            foreach (var item in items)
                ApplyAnnotationsLocked(item);
        }
        return items;
    }

    public async Task<List<LibraryItem>> SearchCatalogAsync(string query, CancellationToken ct = default)
    {
        var q = (query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(q))
            return [];

        var movieTask = _searchService.FetchCinemetaCatalogAsync("movie", search: q, sourceReason: "IMDb Movie", ct: ct);
        var seriesTask = _searchService.FetchCinemetaCatalogAsync("series", search: q, sourceReason: "IMDb Series", ct: ct);
        await Task.WhenAll(movieTask, seriesTask).ConfigureAwait(false);

        var combined = new List<LibraryItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var max = Math.Max(movieTask.Result.Count, seriesTask.Result.Count);
        for (var i = 0; i < max; i++)
        {
            if (i < movieTask.Result.Count && seen.Add(movieTask.Result[i].ImdbId))
                combined.Add(movieTask.Result[i]);
            if (i < seriesTask.Result.Count && seen.Add(seriesTask.Result[i].ImdbId))
                combined.Add(seriesTask.Result[i]);
        }

        lock (_stateLock)
        {
            foreach (var item in combined)
                ApplyAnnotationsLocked(item);
        }

        return combined;
    }

    public async Task<LibraryItem> GetItemDetailsAsync(LibraryItem item, CancellationToken ct = default)
    {
        var detailed = await _searchService
            .FetchFullCinemetaItemAsync(item.Type, item.ImdbId, item.SourceReason, ct)
            .ConfigureAwait(false);

        if (detailed == null)
        {
            lock (_stateLock) ApplyAnnotationsLocked(item);
            return item;
        }

        detailed.SourceReason ??= item.SourceReason;
        lock (_stateLock)
            ApplyAnnotationsLocked(detailed);

        return detailed;
    }

    public async Task<(MediaMetadata Media, List<StreamQualityCandidate> Candidates)> ResolveEligibleTorrentsAsync(
        LibraryItem item,
        int? season = null,
        int? episode = null,
        CancellationToken ct = default)
    {
        var media = item.ToMediaMetadata();
        var primary = await _searchService.SearchForSpecificMediaAsync(media, season, episode, ct: ct).ConfigureAwait(false);
        var combinedResults = new List<TorrentResult>(primary.Results);

        var candidates = BuildQualityCandidates(combinedResults, media, season, episode);

        // If series episode returned < 3 healthy candidates, run an extra season-pack query cleanly
        if (string.Equals(media.Type, "series", StringComparison.OrdinalIgnoreCase) &&
            season.HasValue &&
            episode.HasValue &&
            candidates.Count(c => c.Result.Seeds >= 3 || c.Result.HasUnknownSeeds) < 3)
        {
            try
            {
                var packQuery = $"{media.Name} Season {season.Value}";
                var packResponse = await _searchService
                    .SearchForSpecificMediaAsync(media, season, episode, packQuery, ct)
                    .ConfigureAwait(false);
                combinedResults.AddRange(packResponse.Results);
                candidates = BuildQualityCandidates(combinedResults, media, season, episode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Keep primary results on season-pack fallback error
            }
        }

        return (media, candidates);
    }

    public static List<StreamQualityCandidate> BuildQualityCandidates(
        IEnumerable<TorrentResult> results,
        MediaMetadata? media,
        int? season = null,
        int? episode = null)
    {
        var isSeries = media != null && string.Equals(media.Type, "series", StringComparison.OrdinalIgnoreCase);
        var deduped = new Dictionary<string, TorrentResult>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in results)
        {
            if (r == null || !r.IsLikelyStreamable)
                continue;
            if (string.IsNullOrWhiteSpace(r.Magnet) && string.IsNullOrWhiteSpace(r.Desc))
                continue;

            if (media != null && !MatchesMediaTarget(r, media, isSeries, season, episode))
                continue;

            var hash = MediaQualityHelper.ExtractInfoHashKey(r.Magnet);
            var key = !string.IsNullOrWhiteSpace(hash)
                ? $"hash:{hash}"
                : $"id:{r.Provider}:{r.Title}:{r.SizeBytes}";

            if (!deduped.TryGetValue(key, out var existing) || r.Seeds > existing.Seeds)
                deduped[key] = r;
        }

        var list = deduped.Values
            .Select(r =>
            {
                var tier = MediaQualityHelper.ParseTier(r.Title);
                return new StreamQualityCandidate
                {
                    Result = r,
                    Tier = tier,
                    QualityLabel = MediaQualityHelper.GetLabel(tier, r.Title),
                    MagnetUri = r.Magnet,
                    PreferredFileIndex = r.PreferredFileIndex
                };
            })
            .OrderByDescending(c => c.Seeds)
            .ThenByDescending(c => !string.IsNullOrWhiteSpace(c.MagnetUri) ? 1 : 0)
            .ThenByDescending(c => c.Result.HasUnknownSeeds ? 1 : 0)
            .ThenByDescending(c => (int)c.Tier)
            .ThenBy(c => c.SizeBytes > 0 ? c.SizeBytes : long.MaxValue)
            .ToList();

        return list;
    }

    public static StreamQualityCandidate? SelectBestInitialCandidate(IReadOnlyList<StreamQualityCandidate> candidates)
    {
        if (candidates.Count == 0) return null;

        var healthyDirect = candidates.FirstOrDefault(c =>
            !string.IsNullOrWhiteSpace(c.MagnetUri) &&
            (c.Result.Seeds >= 1 || c.Result.HasUnknownSeeds));

        return healthyDirect ?? candidates[0];
    }

    public static (int? Season, int? Episode) TryExtractSeasonEpisode(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return (null, null);
        var m = ExplicitEpisodeRegex().Match(title);
        if (m.Success &&
            int.TryParse(m.Groups["s"].Value, out var s) &&
            int.TryParse(m.Groups["e"].Value, out var e))
        {
            return (s, e);
        }
        return (null, null);
    }

    public static MediaFileOption? FindMatchingEpisodeFile(
        IReadOnlyList<MediaFileOption> options,
        int? season,
        int? episode)
    {
        if (options.Count == 0 || !season.HasValue || !episode.HasValue)
            return null;

        var videoMatches = options
            .Where(o => o.IsVideo)
            .Where(o =>
            {
                var (s, e) = TryExtractSeasonEpisode(o.RelativePath);
                return s == season.Value && e == episode.Value;
            })
            .ToList();

        return videoMatches.Count == 1 ? videoMatches[0] : videoMatches.FirstOrDefault();
    }

    public static (StreamQualityCandidate Active, List<StreamQualityCandidate> Ranked) BuildQualityCandidatesForSearch(
        TorrentResult chosen,
        IEnumerable<TorrentResult> allResults,
        MediaMetadata? media)
    {
        var (season, episode) = TryExtractSeasonEpisode(chosen.Title);
        var scopedResults = media != null
            ? allResults
            : allResults.Where(r => ReferenceEquals(r, chosen) || HasTitleOverlap(chosen.Title, r.Title));
        var candidates = BuildQualityCandidates(scopedResults, media, season, episode);

        var chosenHash = MediaQualityHelper.ExtractInfoHashKey(chosen.Magnet);
        var active = candidates.FirstOrDefault(c =>
            ReferenceEquals(c.Result, chosen) ||
            (!string.IsNullOrWhiteSpace(chosenHash) &&
             string.Equals(MediaQualityHelper.ExtractInfoHashKey(c.MagnetUri), chosenHash, StringComparison.OrdinalIgnoreCase)) ||
            (string.Equals(c.Title, chosen.Title, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(c.Provider, chosen.Provider, StringComparison.OrdinalIgnoreCase)));

        if (active == null)
        {
            var tier = MediaQualityHelper.ParseTier(chosen.Title);
            active = new StreamQualityCandidate
            {
                Result = chosen,
                Tier = tier,
                QualityLabel = MediaQualityHelper.GetLabel(tier, chosen.Title),
                MagnetUri = chosen.Magnet,
                PreferredFileIndex = chosen.PreferredFileIndex
            };
            candidates.Insert(0, active);
        }

        return (active, candidates);
    }

    private static bool HasTitleOverlap(string a, string b)
    {
        var tokensA = ExtractCoreTokens(a);
        var tokensB = ExtractCoreTokens(b);
        if (tokensA.Count == 0 || tokensB.Count == 0) return false;
        var common = tokensA.Count(t => tokensB.Contains(t));
        var minLen = Math.Min(tokensA.Count, tokensB.Count);
        return common >= Math.Min(2, minLen) && common * 2 >= minLen;
    }

    private static HashSet<string> ExtractCoreTokens(string title)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(title ?? string.Empty, @"[A-Za-z]{2,}"))
        {
            var tok = m.Value.ToLowerInvariant();
            if (tok is "1080p" or "2160p" or "720p" or "480p" or "uhd" or "fhd" or "web" or "webrip"
                or "bluray" or "bdrip" or "x264" or "x265" or "hevc" or "aac" or "dts" or "hdr" or "remux")
                continue;
            set.Add(tok);
            if (set.Count >= 6) break;
        }
        return set;
    }

    private static bool MatchesMediaTarget(
        TorrentResult result,
        MediaMetadata media,
        bool isSeries,
        int? season,
        int? episode)
    {
        var title = result.Title ?? string.Empty;
        var fromTorrentio = string.Equals(result.Provider, "Torrentio", StringComparison.OrdinalIgnoreCase);

        if (!fromTorrentio && !result.IsExactMatch && !SearchService.IsTorrentMatchingMedia(title, media))
            return false;

        if (!isSeries)
        {
            // Never accidentally match TV episode torrents for a movie
            if (ExplicitEpisodeRegex().IsMatch(title))
                return false;
            return true;
        }

        if (season.HasValue && episode.HasValue)
        {
            var epMatches = ExplicitEpisodeRegex().Matches(title);
            if (epMatches.Count > 0)
            {
                foreach (Match m in epMatches)
                {
                    if (int.TryParse(m.Groups["s"].Value, out var s) &&
                        int.TryParse(m.Groups["e"].Value, out var e) &&
                        s == season.Value &&
                        e == episode.Value)
                    {
                        return true;
                    }
                }
                return false;
            }

            // Season pack / multi-episode check
            var seasonMatch = SeasonOnlyRegex().Match(title);
            if (seasonMatch.Success &&
                int.TryParse(seasonMatch.Groups["s"].Value, out var sNum) &&
                sNum != season.Value)
            {
                return false;
            }

            return result.PreferredFileIndex.HasValue || seasonMatch.Success || fromTorrentio ||
                   title.Contains("complete", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private LibraryItem CloneAndAnnotateLocked(LibraryItem src)
    {
        var clone = new LibraryItem
        {
            ImdbId = src.ImdbId,
            Type = src.Type,
            Name = src.Name,
            Poster = src.Poster,
            Background = src.Background,
            Rating = src.Rating,
            Year = src.Year,
            Runtime = src.Runtime,
            Genres = src.Genres.ToList(),
            Director = src.Director?.ToList(),
            Cast = src.Cast?.ToList(),
            Description = src.Description,
            Country = src.Country,
            Awards = src.Awards,
            EpisodesCount = src.EpisodesCount,
            SeasonsCount = src.SeasonsCount,
            Episodes = src.Episodes.ToList(),
            SourceReason = src.SourceReason
        };
        ApplyAnnotationsLocked(clone);
        return clone;
    }

    private void ApplyAnnotationsLocked(LibraryItem item)
    {
        item.IsInWatchlist = _settings.Watchlist.Any(w => MatchesIdentity(w, item.ImdbId, item.Name));

        var watched = _settings.LibraryWatched.FirstOrDefault(w =>
            (!string.IsNullOrWhiteSpace(item.ImdbId) && string.Equals(w.ImdbId, item.ImdbId, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(w.Title, item.Name, StringComparison.OrdinalIgnoreCase));

        if (watched != null)
        {
            item.WatchedProgressFraction = watched.IsCompleted ? 1.0 : watched.ProgressFraction;
            item.ResumeSeason = watched.Season;
            item.ResumeEpisode = watched.Episode;
            item.WatchProgressLabel = watched.IsCompleted
                ? "Watched"
                : watched.EpisodeCode != null
                    ? $"{watched.EpisodeCode} · {watched.PositionFormatted}"
                    : watched.TimeProgressLabel;
        }
        else
        {
            item.WatchedProgressFraction = 0;
            item.ResumeSeason = null;
            item.ResumeEpisode = null;
            item.WatchProgressLabel = string.Empty;
        }
    }

    private static bool MatchesIdentity(LibraryItem existing, string? imdbId, string? title)
    {
        if (!string.IsNullOrWhiteSpace(imdbId) && !string.IsNullOrWhiteSpace(existing.ImdbId) &&
            string.Equals(existing.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase))
            return true;

        return !string.IsNullOrWhiteSpace(title) &&
               string.Equals(existing.Name, title, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ComputeIsCompleted(double posSeconds, double durSeconds)
        => durSeconds > 60 && posSeconds / durSeconds >= 0.92;

    [GeneratedRegex(@"\b(?:S(?<s>\d{1,2})E(?<e>\d{1,2})|(?<s>\d{1,2})x(?<e>\d{2}))\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitEpisodeRegex();

    [GeneratedRegex(@"\b(?:Season\s*(?<s>\d{1,2})|S(?<s>\d{2}))(?!E\d)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonOnlyRegex();

    [GeneratedRegex(@"\b(ubuntu|debian|archlinux|fedora|mint|kali|linux|iso|windows\s*\d*|macos|apk|exe|dmg|msi|software|installer|firmware|driver|ebook|pdf|epub)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonMediaTermRegex();
}
