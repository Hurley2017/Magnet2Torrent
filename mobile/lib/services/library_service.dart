import '../models/torrent_models.dart';
import 'search_service.dart';
import 'settings_service.dart';

/// IMDb-backed Library ecosystem:
/// - Personalized home catalog & recommendations seeded from search history
/// - Watchlist and Continue Watching persistence with episode progression
/// - Seeder-first torrent discovery across all qualities, resolutions & sizes
class LibraryService {
  LibraryService({
    required this.settingsService,
    required this.searchService,
  });

  final SettingsService settingsService;
  final SearchService searchService;

  LibraryHomeCatalog? _cachedCatalog;
  String _cachedSignature = '';
  DateTime _cacheExpiresAt = DateTime.fromMillisecondsSinceEpoch(0);

  List<LibraryItem> getWatchlist() {
    final list = settingsService.getWatchlist();
    for (final item in list) {
      item.isInWatchlist = true;
    }
    return list;
  }

  List<WatchHistoryEntry> getRecentlyWatched() {
    final list = settingsService.getWatchHistory()
      ..sort((a, b) => b.lastWatchedUtc.compareTo(a.lastWatchedUtc));
    return list;
  }

  bool isInWatchlist(String? imdbId, {String? title}) {
    return settingsService
        .getWatchlist()
        .any((w) => _matchesIdentity(w, imdbId, title));
  }

  Future<bool> toggleWatchlist(LibraryItem item) async {
    final list = settingsService.getWatchlist();
    final idx =
        list.indexWhere((w) => _matchesIdentity(w, item.imdbId, item.name));
    final bool saved;
    if (idx >= 0) {
      list.removeAt(idx);
      saved = false;
    } else {
      list.insert(0, item.copyWith(isInWatchlist: true));
      saved = true;
    }
    item.isInWatchlist = saved;
    await settingsService.saveWatchlist(list);
    return saved;
  }

  Future<void> recordSearchMedia(String query, MediaMetadata? media) async {
    final q = query.trim();
    if (q.isEmpty || media == null || media.name.trim().isEmpty) return;
    final list = settingsService.getSearchMediaHistory()
      ..removeWhere((e) =>
          (media.imdbId.isNotEmpty &&
              e.imdbId.toLowerCase() == media.imdbId.toLowerCase()) ||
          e.name.toLowerCase() == media.name.toLowerCase())
      ..insert(
        0,
        RecentSearchMediaEntry(
          query: q,
          imdbId: media.imdbId,
          type: media.type,
          name: media.name,
          poster: media.poster,
          rating: media.rating,
          year: media.year,
          runtime: media.runtime,
          genres: media.genres,
          description: media.description,
          searchedAtUtc: DateTime.now().toUtc(),
        ),
      );
    while (list.length > SettingsService.maxSearchMediaHistory) {
      list.removeLast();
    }
    _cachedCatalog = null;
    await settingsService.saveSearchMediaHistory(list);
  }

  Future<void> recordWatchProgress({
    required LibraryItem item,
    int? season,
    int? episode,
    String? episodeTitle,
    double positionSeconds = 0,
    double durationSeconds = 0,
    String? magnetUri,
    String? torrentTitle,
    String? qualityLabel,
  }) async {
    final key = makeWatchKey(
      imdbId: item.imdbId,
      type: item.type,
      magnetUri: magnetUri,
      titleFallback: item.name,
    );
    final isCompleted =
        durationSeconds > 1 && positionSeconds / durationSeconds >= 0.9;
    final list = settingsService.getWatchHistory()
      ..removeWhere((w) =>
          w.key.toLowerCase() == key.toLowerCase() ||
          (item.imdbId.isNotEmpty &&
              w.imdbId.toLowerCase() == item.imdbId.toLowerCase()))
      ..insert(
        0,
        WatchHistoryEntry(
          key: key,
          imdbId: item.imdbId,
          type: item.type,
          title: item.name,
          episodeTitle: episodeTitle,
          season: season,
          episode: episode,
          poster: item.poster,
          rating: item.rating,
          year: item.year,
          runtime: item.runtime,
          genres: item.genres,
          description: item.description,
          positionSeconds: positionSeconds,
          durationSeconds: durationSeconds,
          lastWatchedUtc: DateTime.now().toUtc(),
          lastMagnetUri: magnetUri,
          lastTorrentTitle: torrentTitle,
          lastQualityLabel: qualityLabel,
          isCompleted: isCompleted,
        ),
      );
    while (list.length > SettingsService.maxWatchHistory) {
      list.removeLast();
    }
    await settingsService.saveWatchHistory(list);
  }

  Future<void> removeWatchHistory(String key) async {
    final list = settingsService.getWatchHistory()
      ..removeWhere((w) => w.key.toLowerCase() == key.toLowerCase());
    await settingsService.saveWatchHistory(list);
  }

  static String makeWatchKey({
    String? imdbId,
    required String type,
    String? magnetUri,
    String? titleFallback,
  }) {
    if (imdbId != null && imdbId.trim().isNotEmpty) {
      final prefix = type.toLowerCase() == 'series' ? 'series' : 'movie';
      return '$prefix:${imdbId.trim().toLowerCase()}';
    }
    final hash = MediaQualityHelper.extractInfoHashKey(magnetUri);
    if (hash != null && hash.isNotEmpty) return 'btih:$hash';
    final clean = (titleFallback ?? 'stream')
        .toLowerCase()
        .replaceAll(RegExp(r'[^a-z0-9]+'), '-')
        .replaceAll(RegExp(r'^-+|-+$'), '');
    return clean.isEmpty ? 'stream:unknown' : 'title:$clean';
  }

  static LibraryEpisodeInfo? findNextEpisode(
    List<LibraryEpisodeInfo> episodes,
    int season,
    int episode,
  ) {
    for (var i = 0; i < episodes.length; i++) {
      if (episodes[i].season == season &&
          episodes[i].episode == episode &&
          i + 1 < episodes.length) {
        return episodes[i + 1];
      }
    }
    return null;
  }

  (int season, int episode)? resolvePreferredEpisode(LibraryItem item) {
    if (!item.isSeries) return null;
    final history = settingsService.getWatchHistory().where((w) =>
        (item.imdbId.isNotEmpty &&
            w.imdbId.toLowerCase() == item.imdbId.toLowerCase()) ||
        w.title.toLowerCase() == item.name.toLowerCase());
    final match = history.isNotEmpty ? history.first : null;
    if (match != null && match.season != null && match.episode != null) {
      if (!match.isCompleted) return (match.season!, match.episode!);
      final next = findNextEpisode(item.episodes, match.season!, match.episode!);
      if (next != null) return (next.season, next.episode);
      return (match.season!, match.episode!);
    }
    final firstRegular = item.episodes.where((e) => e.season > 0);
    if (firstRegular.isNotEmpty) {
      return (firstRegular.first.season, firstRegular.first.episode);
    }
    if (item.episodes.isNotEmpty) {
      return (item.episodes.first.season, item.episodes.first.episode);
    }
    return (1, 1);
  }

  Future<LibraryHomeCatalog> buildHomeCatalog({bool forceRefresh = false}) async {
    final searchMedia = settingsService.getSearchMediaHistory();
    final signature = searchMedia.map((s) => s.imdbId.isNotEmpty ? s.imdbId : s.name).join('|');

    if (!forceRefresh &&
        _cachedCatalog != null &&
        _cachedSignature == signature &&
        _cacheExpiresAt.isAfter(DateTime.now())) {
      _annotateList(_cachedCatalog!.fromSearchHistory);
      _annotateList(_cachedCatalog!.recommendedMovies);
      _annotateList(_cachedCatalog!.recommendedSeries);
      return _cachedCatalog!;
    }

    final genreScores = <String, int>{};
    final movieGenres = <String, int>{};
    final seriesGenres = <String, int>{};

    for (var i = 0; i < searchMedia.length; i++) {
      final weight = (6 - i) < 1 ? 1 : (6 - i);
      final isSeries = searchMedia[i].type.toLowerCase() == 'series';
      for (final g in searchMedia[i].genres) {
        if (g.trim().isEmpty) continue;
        genreScores[g] = (genreScores[g] ?? 0) + weight;
        if (isSeries) {
          seriesGenres[g] = (seriesGenres[g] ?? 0) + weight;
        } else {
          movieGenres[g] = (movieGenres[g] ?? 0) + weight;
        }
      }
    }

    String? topOf(Map<String, int> scores) {
      if (scores.isEmpty) return null;
      final sorted = scores.entries.toList()
        ..sort((a, b) => b.value.compareTo(a.value));
      return sorted.first.key;
    }

    final overallTop = topOf(genreScores);
    final topMovieGenre = topOf(movieGenres) ?? overallTop;
    final topSeriesGenre = topOf(seriesGenres) ?? overallTop;

    final fetched = await Future.wait([
      searchService.fetchCinemetaCatalog('movie', genre: topMovieGenre),
      searchService.fetchCinemetaCatalog('series', genre: topSeriesGenre),
    ]);

    final recMovies = fetched[0];
    final recSeries = fetched[1];
    final fromSearch = <LibraryItem>[];
    final seen = <String>{};

    for (final entry in searchMedia.take(4)) {
      final id = entry.imdbId.isNotEmpty ? entry.imdbId : 'name:${entry.name}';
      if (!seen.add(id.toLowerCase())) continue;
      fromSearch.add(
        LibraryItem(
          imdbId: id,
          type: entry.type,
          name: entry.name,
          poster: entry.poster,
          rating: entry.rating,
          year: entry.year,
          runtime: entry.runtime,
          genres: entry.genres,
          description: entry.description,
        ),
      );
    }

    _annotateList(fromSearch);
    _annotateList(recMovies);
    _annotateList(recSeries);

    final catalog = LibraryHomeCatalog(
      fromSearchHistory: fromSearch,
      recommendedMovies: recMovies,
      recommendedSeries: recSeries,
      searchShelfTitle: searchMedia.isNotEmpty
          ? 'Recommended Based on Your Searches'
          : 'Featured Picks · IMDb',
      moviesShelfTitle: topMovieGenre != null
          ? 'Recommended Movies · $topMovieGenre'
          : 'Recommended Movies',
      seriesShelfTitle: topSeriesGenre != null
          ? 'Recommended Series · $topSeriesGenre'
          : 'Recommended Series',
      activeMovieGenre: topMovieGenre,
      activeSeriesGenre: topSeriesGenre,
    );
    _cachedCatalog = catalog;
    _cachedSignature = signature;
    _cacheExpiresAt = DateTime.now().add(const Duration(minutes: 10));
    return catalog;
  }

  Future<List<LibraryItem>> loadCatalogPage({
    required String type,
    String? genre,
    String? search,
    required int skip,
  }) async {
    final items = await searchService.fetchCinemetaCatalog(
      type,
      genre: (search == null || search.trim().isEmpty) ? genre : null,
      search: search,
      skip: skip,
    );
    _annotateList(items);
    return items;
  }

  Future<LibraryItem> getItemDetails(LibraryItem item) async {
    final full = await searchService.fetchFullCinemetaItem(item.type, item.imdbId);
    final result = full ?? item;
    result.isInWatchlist = isInWatchlist(result.imdbId, title: result.name);
    return result;
  }

  /// Resolves eligible torrents sorted by **highest seeder count** across all
  /// qualities, resolutions, and sizes (matching v4.2.0/v4.3.0 desktop behavior).
  Future<List<StreamQualityCandidate>> resolveEligibleTorrents(
    LibraryItem item, {
    int? season,
    int? episode,
  }) async {
    final media = item.toMediaMetadata();
    final response = await searchService.searchForSpecificMedia(
      media,
      season: season,
      episode: episode,
    );
    return buildSeederFirstCandidates(response.results, media);
  }

  static List<StreamQualityCandidate> buildSeederFirstCandidates(
    List<TorrentResult> results,
    MediaMetadata media,
  ) {
    final seenHashes = <String>{};
    final filtered = <TorrentResult>[];

    for (final r in results) {
      if (!r.isLikelyStreamable) continue;
      if (!r.isExactMatch && !SearchService.isTorrentMatchingMedia(r.title, media)) {
        continue;
      }
      final hashKey = MediaQualityHelper.extractInfoHashKey(r.magnet) ??
          r.infoHash?.toLowerCase() ??
          r.id.toLowerCase();
      if (!seenHashes.add(hashKey)) continue;
      filtered.add(r);
    }

    // Strict highest-seeder sorting across all qualities, resolutions & sizes.
    filtered.sort((a, b) {
      final sCmp = b.seeds.compareTo(a.seeds);
      if (sCmp != 0) return sCmp;
      final rCmp = MediaQualityHelper.resolutionRank(b.title)
          .compareTo(MediaQualityHelper.resolutionRank(a.title));
      if (rCmp != 0) return rCmp;
      return b.sizeBytes.compareTo(a.sizeBytes);
    });

    return filtered
        .map(
          (r) => StreamQualityCandidate(
            result: r,
            qualityLabel: r.qualityBadge,
            resolutionRank: MediaQualityHelper.resolutionRank(r.title),
            badgeDetail: MediaQualityHelper.describeCandidate(r),
          ),
        )
        .toList();
  }

  void _annotateList(List<LibraryItem> items) {
    final watchlist = settingsService.getWatchlist();
    for (final item in items) {
      item.isInWatchlist =
          watchlist.any((w) => _matchesIdentity(w, item.imdbId, item.name));
    }
  }

  static bool _matchesIdentity(LibraryItem a, String? imdbId, String? title) {
    if (imdbId != null &&
        imdbId.trim().isNotEmpty &&
        a.imdbId.trim().toLowerCase() == imdbId.trim().toLowerCase()) {
      return true;
    }
    if (title != null &&
        title.trim().isNotEmpty &&
        a.name.trim().toLowerCase() == title.trim().toLowerCase()) {
      return true;
    }
    return false;
  }
}
