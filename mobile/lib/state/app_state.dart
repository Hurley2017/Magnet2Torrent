import 'package:flutter/foundation.dart';

import '../models/torrent_models.dart';
import '../services/library_service.dart';
import '../services/provider_config_service.dart';
import '../services/search_service.dart';
import '../services/settings_service.dart';
import '../services/torrent_engine.dart';

enum SearchSortMode { bestMatch, seeds, size, speed }

/// Root application state shared across Library, Search, Downloads, and Settings tabs.
class AppState extends ChangeNotifier {
  AppState({
    required this.settingsService,
    required this.configService,
    required this.searchService,
    required this.libraryService,
    required this.torrentEngine,
  });

  final SettingsService settingsService;
  final ProviderConfigService configService;
  final SearchService searchService;
  final LibraryService libraryService;
  final TorrentEngine torrentEngine;

  int currentTab = 0;
  bool termsAccepted = false;

  // OTA banner state
  bool isCheckingProviders = false;
  String? otaBannerMessage;
  String? otaStatusMessage;

  // Library state
  bool libraryFilterSeries = false;
  bool isLoadingLibrary = false;
  bool isLoadingMoreLibrary = false;
  bool hasMoreMovies = true;
  bool hasMoreSeries = true;
  String librarySearchQuery = '';
  LibraryHomeCatalog? homeCatalog;
  final List<LibraryItem> movieCatalogItems = [];
  final List<LibraryItem> seriesCatalogItems = [];
  List<LibraryItem> watchlistItems = [];
  List<WatchHistoryEntry> continueWatching = [];
  String? libraryError;

  // Search state
  bool isSearching = false;
  String lastSearchQuery = '';
  SearchResponse? searchResponse;
  final List<ProviderStat> liveProviderStats = [];
  final List<TorrentResult> liveResults = [];
  MediaMetadata? liveMedia;
  String? searchError;
  bool filterExactOnly = false;
  String filterQuality = 'All'; // All | 4K | 1080p | 720p
  String filterProvider = 'All';
  String filterKeyword = '';
  SearchSortMode sortMode = SearchSortMode.bestMatch;

  // Downloads / handoffs state
  List<DownloadEntry> downloads = [];
  String downloadFilter = 'All'; // All | HandedOff | Queued | Completed

  void initialize() {
    termsAccepted = settingsService.termsAccepted;
    watchlistItems = libraryService.getWatchlist();
    continueWatching = libraryService.getRecentlyWatched();
    downloads = settingsService.getDownloads();
    notifyListeners();
  }

  Future<void> acceptTerms() async {
    termsAccepted = true;
    await settingsService.setTermsAccepted(true);
    notifyListeners();
    await loadLibraryHome();
    checkForProviderUpdates(silent: true);
  }

  void setTab(int index) {
    if (currentTab == index) return;
    currentTab = index;
    notifyListeners();
  }

  // ─── Library ───────────────────────────────────────────────────────────────

  List<LibraryItem> get activeCatalogItems =>
      libraryFilterSeries ? seriesCatalogItems : movieCatalogItems;

  LibraryItem? get spotlightItem {
    final active = activeCatalogItems;
    if (active.isNotEmpty) return active.first;
    final cat = homeCatalog;
    if (cat == null) return null;
    final list = libraryFilterSeries ? cat.recommendedSeries : cat.recommendedMovies;
    return list.isNotEmpty ? list.first : null;
  }

  void setLibraryFilterSeries(bool series) {
    if (libraryFilterSeries == series) return;
    libraryFilterSeries = series;
    notifyListeners();
    if (activeCatalogItems.isEmpty) {
      loadLibraryHome();
    }
  }

  Future<void> loadLibraryHome({bool forceRefresh = false}) async {
    if (isLoadingLibrary) return;
    isLoadingLibrary = true;
    libraryError = null;
    notifyListeners();

    try {
      watchlistItems = libraryService.getWatchlist();
      continueWatching = libraryService.getRecentlyWatched();

      if (librarySearchQuery.trim().isNotEmpty) {
        final type = libraryFilterSeries ? 'series' : 'movie';
        final hits = await libraryService.loadCatalogPage(
          type: type,
          search: librarySearchQuery.trim(),
          skip: 0,
        );
        if (libraryFilterSeries) {
          seriesCatalogItems
            ..clear()
            ..addAll(hits);
          hasMoreSeries = false;
        } else {
          movieCatalogItems
            ..clear()
            ..addAll(hits);
          hasMoreMovies = false;
        }
      } else {
        final catalog =
            await libraryService.buildHomeCatalog(forceRefresh: forceRefresh);
        homeCatalog = catalog;
        movieCatalogItems
          ..clear()
          ..addAll(catalog.recommendedMovies);
        seriesCatalogItems
          ..clear()
          ..addAll(catalog.recommendedSeries);
        hasMoreMovies = catalog.recommendedMovies.isNotEmpty;
        hasMoreSeries = catalog.recommendedSeries.isNotEmpty;
      }
    } catch (e) {
      libraryError = e.toString();
    } finally {
      isLoadingLibrary = false;
      notifyListeners();
    }
  }

  Future<void> searchLibraryCatalog(String query) async {
    librarySearchQuery = query.trim();
    await loadLibraryHome(forceRefresh: true);
  }

  Future<void> loadMoreLibrary() async {
    if (isLoadingMoreLibrary || isLoadingLibrary) return;
    if (librarySearchQuery.trim().isNotEmpty) return;
    final isSeries = libraryFilterSeries;
    if (isSeries ? !hasMoreSeries : !hasMoreMovies) return;

    isLoadingMoreLibrary = true;
    notifyListeners();
    try {
      final list = isSeries ? seriesCatalogItems : movieCatalogItems;
      final genre = isSeries
          ? homeCatalog?.activeSeriesGenre
          : homeCatalog?.activeMovieGenre;
      final page = await libraryService.loadCatalogPage(
        type: isSeries ? 'series' : 'movie',
        genre: genre,
        skip: list.length,
      );
      final existingIds = list.map((e) => e.imdbId.toLowerCase()).toSet();
      final added = page
          .where((e) => existingIds.add(e.imdbId.toLowerCase()))
          .toList();
      list.addAll(added);
      if (isSeries) {
        hasMoreSeries = added.isNotEmpty;
      } else {
        hasMoreMovies = added.isNotEmpty;
      }
    } finally {
      isLoadingMoreLibrary = false;
      notifyListeners();
    }
  }

  Future<bool> toggleWatchlist(LibraryItem item) async {
    final saved = await libraryService.toggleWatchlist(item);
    watchlistItems = libraryService.getWatchlist();
    for (final list in [movieCatalogItems, seriesCatalogItems]) {
      for (final x in list) {
        if (x.imdbId.toLowerCase() == item.imdbId.toLowerCase()) {
          x.isInWatchlist = saved;
        }
      }
    }
    notifyListeners();
    return saved;
  }

  Future<void> removeContinueWatching(String key) async {
    await libraryService.removeWatchHistory(key);
    continueWatching = libraryService.getRecentlyWatched();
    notifyListeners();
  }

  Future<bool> triggerTorrentAction({
    required TorrentResult torrent,
    required bool isStream,
    LibraryItem? mediaItem,
    int? season,
    int? episode,
    String? episodeTitle,
  }) async {
    final magnet = await searchService.resolveMagnetLink(torrent);
    final launched = isStream
        ? await torrentEngine.startStream(
            magnetUri: magnet,
            title: torrent.title,
            fileIndex: torrent.preferredFileIndex,
          )
        : await torrentEngine.startDownload(
            magnetUri: magnet,
            title: torrent.title,
          );

    final entry = DownloadEntry(
      id: '${DateTime.now().millisecondsSinceEpoch}-${torrent.id}',
      title: torrent.title,
      magnetUri: magnet,
      sizeLabel: torrent.sizeLabel,
      provider: torrent.provider,
      seeds: torrent.seeds,
      status: launched ? DownloadStatus.handedOff : DownloadStatus.queued,
      addedUtc: DateTime.now().toUtc(),
      isStreamRequest: isStream,
    );
    downloads.removeWhere((d) => d.magnetUri == magnet);
    downloads.insert(0, entry);
    await settingsService.saveDownloads(downloads);

    if (mediaItem != null) {
      await libraryService.recordWatchProgress(
        item: mediaItem,
        season: season,
        episode: episode,
        episodeTitle: episodeTitle,
        magnetUri: magnet,
        torrentTitle: torrent.title,
        qualityLabel: torrent.qualityBadge,
      );
      continueWatching = libraryService.getRecentlyWatched();
    }

    notifyListeners();
    return launched;
  }

  // ─── Search ────────────────────────────────────────────────────────────────

  List<TorrentResult> get filteredSearchResults {
    final kw = filterKeyword.trim().toLowerCase();
    final filtered = liveResults.where((r) {
      if (filterExactOnly && !r.isExactMatch) return false;
      if (filterQuality != 'All' && r.qualityBadge != filterQuality) return false;
      if (filterProvider != 'All' && r.provider != filterProvider) return false;
      if (kw.isNotEmpty && !r.title.toLowerCase().contains(kw)) return false;
      return true;
    }).toList();

    switch (sortMode) {
      case SearchSortMode.bestMatch:
        filtered.sort((a, b) {
          if (a.isExactMatch != b.isExactMatch) return a.isExactMatch ? -1 : 1;
          return b.seeds.compareTo(a.seeds);
        });
      case SearchSortMode.seeds:
        filtered.sort((a, b) => b.seeds.compareTo(a.seeds));
      case SearchSortMode.size:
        filtered.sort((a, b) => b.sizeBytes.compareTo(a.sizeBytes));
      case SearchSortMode.speed:
        filtered.sort((a, b) {
          final tCmp = a.speedTier.index.compareTo(b.speedTier.index);
          return tCmp != 0 ? tCmp : b.seeds.compareTo(a.seeds);
        });
    }
    return filtered;
  }

  Future<void> runSearch(String query, {bool bypassCache = false}) async {
    final q = query.trim();
    if (q.isEmpty) return;

    currentTab = 1;
    lastSearchQuery = q;
    isSearching = true;
    searchError = null;
    searchResponse = null;
    liveProviderStats.clear();
    liveResults.clear();
    liveMedia = null;
    filterExactOnly = false;
    filterQuality = 'All';
    filterProvider = 'All';
    filterKeyword = '';
    notifyListeners();

    await settingsService.addRecentSearch(q);

    try {
      final response = await searchService.searchProgressive(
        q,
        bypassCache: bypassCache,
        onProviderCompleted: (stat, items) {
          liveProviderStats.add(stat);
          liveResults.addAll(items);
          notifyListeners();
        },
        onMediaResolved: (media) {
          liveMedia = media;
          notifyListeners();
        },
      );
      searchResponse = response;
      liveProviderStats
        ..clear()
        ..addAll(response.providerStats);
      liveResults
        ..clear()
        ..addAll(response.results);
      liveMedia = response.media;

      if (response.media != null) {
        await libraryService.recordSearchMedia(q, response.media);
      }
    } catch (e) {
      searchError = e.toString();
    } finally {
      isSearching = false;
      notifyListeners();
    }
  }

  void updateSearchFilters({
    bool? exactOnly,
    String? quality,
    String? provider,
    String? keyword,
    SearchSortMode? sort,
  }) {
    if (exactOnly != null) filterExactOnly = exactOnly;
    if (quality != null) filterQuality = quality;
    if (provider != null) filterProvider = provider;
    if (keyword != null) filterKeyword = keyword;
    if (sort != null) sortMode = sort;
    notifyListeners();
  }

  // ─── Downloads / Magnet Handoffs ───────────────────────────────────────────

  List<DownloadEntry> get filteredDownloads {
    return downloads.where((d) {
      return switch (downloadFilter) {
        'HandedOff' => d.status == DownloadStatus.handedOff,
        'Queued' => d.status == DownloadStatus.queued,
        'Completed' => d.status == DownloadStatus.completed,
        _ => true,
      };
    }).toList();
  }

  void setDownloadFilter(String filter) {
    downloadFilter = filter;
    notifyListeners();
  }

  Future<bool> addDirectMagnet(String magnetUri, {String? title}) async {
    final trimmed = magnetUri.trim();
    if (!trimmed.toLowerCase().startsWith('magnet:?')) return false;
    final safeTitle = (title == null || title.trim().isEmpty)
        ? (_extractDn(trimmed) ?? 'Magnet Transfer')
        : title.trim();
    final launched = await torrentEngine.startDownload(
      magnetUri: trimmed,
      title: safeTitle,
    );
    downloads.removeWhere((d) => d.magnetUri == trimmed);
    downloads.insert(
      0,
      DownloadEntry(
        id: '${DateTime.now().millisecondsSinceEpoch}-direct',
        title: safeTitle,
        magnetUri: trimmed,
        status: launched ? DownloadStatus.handedOff : DownloadStatus.queued,
        addedUtc: DateTime.now().toUtc(),
      ),
    );
    await settingsService.saveDownloads(downloads);
    notifyListeners();
    return launched;
  }

  Future<void> removeDownload(String id) async {
    downloads.removeWhere((d) => d.id == id);
    await settingsService.saveDownloads(downloads);
    notifyListeners();
  }

  Future<void> clearDownloads() async {
    downloads.clear();
    await settingsService.saveDownloads(downloads);
    notifyListeners();
  }

  // ─── OTA Providers ─────────────────────────────────────────────────────────

  Future<void> checkForProviderUpdates({bool silent = false}) async {
    isCheckingProviders = true;
    if (!silent) otaStatusMessage = 'Checking for provider updates...';
    notifyListeners();

    final res = await configService.checkForUpdate();
    isCheckingProviders = false;
    if (res.hasUpdate) {
      otaBannerMessage =
          'New provider catalog v${res.latestVersion} available. Tap Update to hot-reload.';
      otaStatusMessage = 'Update available: v${res.latestVersion}';
    } else if (res.error != null && !silent) {
      otaStatusMessage = 'Check failed: ${res.error}';
    } else if (!silent) {
      otaStatusMessage = 'Up to date (v${configService.activeConfig.version}).';
    }
    notifyListeners();
  }

  Future<void> applyOtaUpdate() async {
    final ok = await configService.applyPendingUpdate();
    if (ok) {
      searchService.clearCache();
      otaBannerMessage = null;
      otaStatusMessage =
          'Updated providers.json to v${configService.activeConfig.version}.';
      notifyListeners();
    }
  }

  void dismissOtaBanner() {
    configService.dismissPendingUpdate();
    otaBannerMessage = null;
    notifyListeners();
  }

  Future<void> clearHistory() async {
    await settingsService.clearRecentSearches();
    await loadLibraryHome(forceRefresh: true);
  }

  static String? _extractDn(String magnetUri) {
    final qIdx = magnetUri.indexOf('?');
    if (qIdx < 0) return null;
    for (final part in magnetUri.substring(qIdx + 1).split('&')) {
      if (part.toLowerCase().startsWith('dn=') && part.length > 3) {
        return Uri.decodeQueryComponent(part.substring(3));
      }
    }
    return null;
  }
}
