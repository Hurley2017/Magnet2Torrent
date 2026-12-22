import 'dart:convert';

enum TorrentSpeedTier { fast, moderate, slow }

enum DownloadStatus { queued, handedOff, completed, failed }

class ProviderSkipRule {
  const ProviderSkipRule({required this.field, required this.equals});

  final String field;
  final String equals;

  factory ProviderSkipRule.fromJson(Map<String, dynamic> json) =>
      ProviderSkipRule(
        field: (json['field'] ?? '').toString(),
        equals: (json['equals'] ?? '').toString(),
      );
}

class HtmlFieldRule {
  const HtmlFieldRule({
    required this.selector,
    this.attr,
    this.eq,
    this.resolveUrl = false,
    this.regex,
    this.regexGroup,
    this.splitBefore,
    this.slice,
    this.removeSelector,
  });

  final String selector;
  final String? attr;
  final int? eq;
  final bool resolveUrl;
  final String? regex;
  final int? regexGroup;
  final String? splitBefore;
  final int? slice;
  final String? removeSelector;

  factory HtmlFieldRule.fromJson(Map<String, dynamic> json) => HtmlFieldRule(
        selector: (json['selector'] ?? '').toString(),
        attr: json['attr']?.toString(),
        eq: json['eq'] is int ? json['eq'] as int : null,
        resolveUrl: json['resolveUrl'] == true,
        regex: json['regex']?.toString(),
        regexGroup: json['regexGroup'] is int ? json['regexGroup'] as int : null,
        splitBefore: json['splitBefore']?.toString(),
        slice: json['slice'] is int ? json['slice'] as int : null,
        removeSelector: json['removeSelector']?.toString(),
      );
}

class ProviderDefinition {
  const ProviderDefinition({
    required this.name,
    required this.description,
    required this.baseUrl,
    required this.supportsDirectMagnet,
    required this.type,
    required this.idPrefix,
    this.hasUnknownSeeds = false,
    this.method = 'GET',
    this.queryTransform,
    this.queryMode,
    this.urlTemplate,
    this.bodyTemplate,
    this.rootKind,
    this.itemsPath,
    this.expandArray,
    this.skipWhen = const [],
    this.jsonFields = const {},
    this.mirrors = const [],
    this.pathTemplate,
    this.rowSelector,
    this.skipRows = 0,
    this.htmlFields = const {},
    this.movieUrlTemplate,
    this.seriesUrlTemplate,
  });

  final String name;
  final String description;
  final String baseUrl;
  final bool supportsDirectMagnet;
  final String type; // json | html | stremio
  final String idPrefix;
  final bool hasUnknownSeeds;
  final String method;
  final String? queryTransform;
  final String? queryMode;
  final String? urlTemplate;
  final Map<String, dynamic>? bodyTemplate;
  final String? rootKind;
  final String? itemsPath;
  final String? expandArray;
  final List<ProviderSkipRule> skipWhen;
  final Map<String, dynamic> jsonFields;
  final List<String> mirrors;
  final String? pathTemplate;
  final String? rowSelector;
  final int skipRows;
  final Map<String, HtmlFieldRule> htmlFields;
  final String? movieUrlTemplate;
  final String? seriesUrlTemplate;

  factory ProviderDefinition.fromJson(Map<String, dynamic> json) {
    final skipList = (json['skipWhen'] as List<dynamic>? ?? const [])
        .whereType<Map<String, dynamic>>()
        .map(ProviderSkipRule.fromJson)
        .toList();
    final htmlMap = <String, HtmlFieldRule>{};
    final rawHtml = json['htmlFields'];
    if (rawHtml is Map<String, dynamic>) {
      rawHtml.forEach((key, value) {
        if (value is Map<String, dynamic>) {
          htmlMap[key] = HtmlFieldRule.fromJson(value);
        }
      });
    }
    return ProviderDefinition(
      name: (json['name'] ?? '').toString(),
      description: (json['description'] ?? '').toString(),
      baseUrl: (json['baseUrl'] ?? '').toString(),
      supportsDirectMagnet: json['supportsDirectMagnet'] == true,
      type: (json['type'] ?? 'json').toString().toLowerCase(),
      idPrefix: (json['idPrefix'] ?? '').toString(),
      hasUnknownSeeds: json['hasUnknownSeeds'] == true,
      method: (json['method'] ?? 'GET').toString().toUpperCase(),
      queryTransform: json['queryTransform']?.toString(),
      queryMode: json['queryMode']?.toString(),
      urlTemplate: json['urlTemplate']?.toString(),
      bodyTemplate: json['bodyTemplate'] is Map<String, dynamic>
          ? Map<String, dynamic>.from(json['bodyTemplate'] as Map)
          : null,
      rootKind: json['rootKind']?.toString(),
      itemsPath: json['itemsPath']?.toString(),
      expandArray: json['expandArray']?.toString(),
      skipWhen: skipList,
      jsonFields: json['jsonFields'] is Map<String, dynamic>
          ? Map<String, dynamic>.from(json['jsonFields'] as Map)
          : const {},
      mirrors: (json['mirrors'] as List<dynamic>? ?? const [])
          .map((e) => e.toString())
          .toList(),
      pathTemplate: json['pathTemplate']?.toString(),
      rowSelector: json['rowSelector']?.toString(),
      skipRows: json['skipRows'] is int ? json['skipRows'] as int : 0,
      htmlFields: htmlMap,
      movieUrlTemplate: json['movieUrlTemplate']?.toString(),
      seriesUrlTemplate: json['seriesUrlTemplate']?.toString(),
    );
  }
}

class ProvidersConfig {
  const ProvidersConfig({
    required this.schemaVersion,
    required this.version,
    required this.updatedAt,
    required this.releaseNotes,
    required this.defaultRemoteUrl,
    required this.fallbackRemoteUrl,
    required this.defaultTrackers,
    required this.extraPublicTrackers,
    required this.allowedMagnetHosts,
    required this.rawMagnetRegex,
    required this.providers,
  });

  final int schemaVersion;
  final String version;
  final String updatedAt;
  final String releaseNotes;
  final String defaultRemoteUrl;
  final String fallbackRemoteUrl;
  final List<String> defaultTrackers;
  final List<String> extraPublicTrackers;
  final List<String> allowedMagnetHosts;
  final String rawMagnetRegex;
  final List<ProviderDefinition> providers;

  List<String> get allTrackers =>
      <String>{...defaultTrackers, ...extraPublicTrackers}.toList();

  static ProvidersConfig? tryParse(String rawJson) {
    try {
      final decoded = jsonDecode(rawJson);
      if (decoded is! Map<String, dynamic>) return null;
      final rawProviders = decoded['providers'];
      if (rawProviders is! List || rawProviders.isEmpty) return null;
      final providers = rawProviders
          .whereType<Map<String, dynamic>>()
          .map(ProviderDefinition.fromJson)
          .where((p) => p.name.isNotEmpty && p.baseUrl.startsWith('https://'))
          .toList();
      if (providers.isEmpty) return null;
      final resolver = decoded['magnetResolver'] as Map<String, dynamic>?;
      return ProvidersConfig(
        schemaVersion: decoded['schemaVersion'] is int
            ? decoded['schemaVersion'] as int
            : 1,
        version: (decoded['version'] ?? '1.0.0').toString(),
        updatedAt: (decoded['updatedAt'] ?? '').toString(),
        releaseNotes: (decoded['releaseNotes'] ?? '').toString(),
        defaultRemoteUrl: (decoded['defaultRemoteUrl'] ?? '').toString(),
        fallbackRemoteUrl: (decoded['fallbackRemoteUrl'] ?? '').toString(),
        defaultTrackers: (decoded['defaultTrackers'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        extraPublicTrackers:
            (decoded['extraPublicTrackers'] as List<dynamic>? ?? const [])
                .map((e) => e.toString())
                .toList(),
        allowedMagnetHosts:
            (decoded['allowedMagnetHosts'] as List<dynamic>? ?? const [])
                .map((e) => e.toString().toLowerCase())
                .toList(),
        rawMagnetRegex: (resolver?['rawMagnetRegex'] ??
                r'''magnet:\?xt=urn:btih:[A-Za-z0-9]{32,40}[^"'\s<>]*''')
            .toString(),
        providers: providers,
      );
    } catch (_) {
      return null;
    }
  }
}

class ProviderStat {
  const ProviderStat({
    required this.name,
    required this.status, // ok | empty | timeout | blocked | error
    required this.count,
    required this.durationMs,
    this.error,
  });

  final String name;
  final String status;
  final int count;
  final int durationMs;
  final String? error;
}

class TorrentResult {
  TorrentResult({
    required this.id,
    required this.title,
    required this.provider,
    this.magnet,
    this.infoHash,
    this.descUrl,
    this.sizeBytes = 0,
    this.sizeLabel = 'N/A',
    this.seeds = 0,
    this.peers = 0,
    this.hasUnknownSeeds = false,
    this.timeLabel = '',
    this.publishedUnix = 0,
    this.preferredFileIndex,
    this.isExactMatch = false,
    this.isLikelyStreamable = true,
    this.trackerCount = 0,
    this.speedTier = TorrentSpeedTier.slow,
    this.speedLabel = 'Slow',
    this.speedDetail = '',
  });

  final String id;
  final String title;
  final String provider;
  String? magnet;
  final String? infoHash;
  final String? descUrl;
  final int sizeBytes;
  final String sizeLabel;
  final int seeds;
  final int peers;
  final bool hasUnknownSeeds;
  final String timeLabel;
  final int publishedUnix;
  final int? preferredFileIndex;
  bool isExactMatch;
  bool isLikelyStreamable;
  int trackerCount;
  TorrentSpeedTier speedTier;
  String speedLabel;
  String speedDetail;

  bool get hasDirectMagnet =>
      magnet != null && magnet!.toLowerCase().startsWith('magnet:?');

  String get seedsLabel => hasUnknownSeeds && seeds <= 0 ? '?' : '$seeds';

  String get qualityBadge => MediaQualityHelper.extractQualityBadge(title);
}

class MediaMetadata {
  const MediaMetadata({
    required this.imdbId,
    required this.type, // movie | series
    required this.name,
    this.poster,
    this.background,
    this.rating,
    this.year,
    this.runtime,
    this.genres = const [],
    this.director = const [],
    this.cast = const [],
    this.description,
    this.country,
  });

  final String imdbId;
  final String type;
  final String name;
  final String? poster;
  final String? background;
  final String? rating;
  final String? year;
  final String? runtime;
  final List<String> genres;
  final List<String> director;
  final List<String> cast;
  final String? description;
  final String? country;
}

class LibraryEpisodeInfo {
  const LibraryEpisodeInfo({
    required this.id,
    required this.season,
    required this.episode,
    required this.title,
    this.released,
    this.overview,
    this.thumbnail,
  });

  final String id;
  final int season;
  final int episode;
  final String title;
  final String? released;
  final String? overview;
  final String? thumbnail;

  String get code =>
      'S${season.toString().padLeft(2, '0')}E${episode.toString().padLeft(2, '0')}';

  factory LibraryEpisodeInfo.fromJson(Map<String, dynamic> json) =>
      LibraryEpisodeInfo(
        id: (json['id'] ?? '').toString(),
        season: (json['season'] as num?)?.toInt() ?? 1,
        episode: (json['episode'] as num?)?.toInt() ??
            (json['number'] as num?)?.toInt() ??
            1,
        title: (json['title'] ?? json['name'] ?? '').toString(),
        released: json['released']?.toString(),
        overview: (json['overview'] ?? json['description'])?.toString(),
        thumbnail: json['thumbnail']?.toString(),
      );
}

class LibraryItem {
  LibraryItem({
    required this.imdbId,
    required this.type,
    required this.name,
    this.poster,
    this.background,
    this.rating,
    this.year,
    this.runtime,
    this.genres = const [],
    this.director = const [],
    this.cast = const [],
    this.description,
    this.country,
    this.episodes = const [],
    this.isInWatchlist = false,
    this.sourceReason,
  });

  final String imdbId;
  final String type;
  final String name;
  final String? poster;
  final String? background;
  final String? rating;
  final String? year;
  final String? runtime;
  final List<String> genres;
  final List<String> director;
  final List<String> cast;
  final String? description;
  final String? country;
  final List<LibraryEpisodeInfo> episodes;
  bool isInWatchlist;
  final String? sourceReason;

  bool get isSeries => type.toLowerCase() == 'series';
  String get typeBadge => isSeries ? 'SERIES' : 'MOVIE';

  String? get ratingBadge {
    final r = (rating ?? '').trim();
    if (r.isEmpty || r == '0' || r == '0.0') return null;
    return '★ $r';
  }

  String get cardMetaLine {
    final parts = <String>[
      if (year != null && year!.trim().isNotEmpty) year!.trim(),
      if (runtime != null && runtime!.trim().isNotEmpty) runtime!.trim(),
    ];
    return parts.isEmpty ? (isSeries ? 'TV Series' : 'Movie') : parts.join(' • ');
  }

  MediaMetadata toMediaMetadata() => MediaMetadata(
        imdbId: imdbId,
        type: type,
        name: name,
        poster: poster,
        background: background,
        rating: rating,
        year: year,
        runtime: runtime,
        genres: genres,
        director: director,
        cast: cast,
        description: description,
        country: country,
      );

  LibraryItem copyWith({
    String? poster,
    String? background,
    String? rating,
    String? year,
    String? runtime,
    List<String>? genres,
    List<String>? director,
    List<String>? cast,
    String? description,
    String? country,
    List<LibraryEpisodeInfo>? episodes,
    bool? isInWatchlist,
    String? sourceReason,
  }) =>
      LibraryItem(
        imdbId: imdbId,
        type: type,
        name: name,
        poster: poster ?? this.poster,
        background: background ?? this.background,
        rating: rating ?? this.rating,
        year: year ?? this.year,
        runtime: runtime ?? this.runtime,
        genres: genres ?? this.genres,
        director: director ?? this.director,
        cast: cast ?? this.cast,
        description: description ?? this.description,
        country: country ?? this.country,
        episodes: episodes ?? this.episodes,
        isInWatchlist: isInWatchlist ?? this.isInWatchlist,
        sourceReason: sourceReason ?? this.sourceReason,
      );

  Map<String, dynamic> toJson() => {
        'imdbId': imdbId,
        'type': type,
        'name': name,
        'poster': poster,
        'background': background,
        'rating': rating,
        'year': year,
        'runtime': runtime,
        'genres': genres,
        'director': director,
        'cast': cast,
        'description': description,
        'country': country,
      };

  factory LibraryItem.fromJson(Map<String, dynamic> json) => LibraryItem(
        imdbId: (json['imdbId'] ?? '').toString(),
        type: (json['type'] ?? 'movie').toString(),
        name: (json['name'] ?? '').toString(),
        poster: json['poster']?.toString(),
        background: json['background']?.toString(),
        rating: json['rating']?.toString(),
        year: json['year']?.toString(),
        runtime: json['runtime']?.toString(),
        genres: (json['genres'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        director: (json['director'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        cast: (json['cast'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        description: json['description']?.toString(),
        country: json['country']?.toString(),
      );
}

class WatchHistoryEntry {
  WatchHistoryEntry({
    required this.key,
    required this.imdbId,
    required this.type,
    required this.title,
    this.episodeTitle,
    this.season,
    this.episode,
    this.poster,
    this.rating,
    this.year,
    this.runtime,
    this.genres = const [],
    this.description,
    this.positionSeconds = 0,
    this.durationSeconds = 0,
    required this.lastWatchedUtc,
    this.lastMagnetUri,
    this.lastTorrentTitle,
    this.lastQualityLabel,
    this.isCompleted = false,
  });

  final String key;
  final String imdbId;
  final String type;
  final String title;
  final String? episodeTitle;
  final int? season;
  final int? episode;
  final String? poster;
  final String? rating;
  final String? year;
  final String? runtime;
  final List<String> genres;
  final String? description;
  final double positionSeconds;
  final double durationSeconds;
  final DateTime lastWatchedUtc;
  final String? lastMagnetUri;
  final String? lastTorrentTitle;
  final String? lastQualityLabel;
  final bool isCompleted;

  bool get isSeries => type.toLowerCase() == 'series';
  String get typeBadge => isSeries ? 'SERIES' : 'MOVIE';

  String? get ratingBadge {
    final r = (rating ?? '').trim();
    if (r.isEmpty || r == '0' || r == '0.0') return null;
    return '★ $r';
  }

  double get progressFraction {
    if (durationSeconds <= 1) return isCompleted ? 1.0 : 0.0;
    return (positionSeconds / durationSeconds).clamp(0.0, 1.0);
  }

  String get cardFooterMeta {
    if (isSeries && season != null && episode != null) {
      return 'S${season!.toString().padLeft(2, '0')}E${episode!.toString().padLeft(2, '0')}';
    }
    return [
      if (year != null && year!.isNotEmpty) year!,
      if (lastQualityLabel != null && lastQualityLabel!.isNotEmpty)
        lastQualityLabel!,
    ].join(' • ');
  }

  String get timestampBadgeLine {
    if (isCompleted) return 'Completed';
    if (durationSeconds > 1 && positionSeconds > 0) {
      return '${_fmt(positionSeconds)} / ${_fmt(durationSeconds)}';
    }
    if (positionSeconds > 0) return 'At ${_fmt(positionSeconds)}';
    return 'Opened in client';
  }

  LibraryItem toLibraryItem() => LibraryItem(
        imdbId: imdbId,
        type: type,
        name: title,
        poster: poster,
        rating: rating,
        year: year,
        runtime: runtime,
        genres: genres,
        description: description,
      );

  static String _fmt(double seconds) {
    final total = seconds.round().clamp(0, 864000);
    final h = total ~/ 3600;
    final m = (total % 3600) ~/ 60;
    final s = total % 60;
    if (h > 0) {
      return '$h:${m.toString().padLeft(2, '0')}:${s.toString().padLeft(2, '0')}';
    }
    return '${m.toString().padLeft(2, '0')}:${s.toString().padLeft(2, '0')}';
  }

  Map<String, dynamic> toJson() => {
        'key': key,
        'imdbId': imdbId,
        'type': type,
        'title': title,
        'episodeTitle': episodeTitle,
        'season': season,
        'episode': episode,
        'poster': poster,
        'rating': rating,
        'year': year,
        'runtime': runtime,
        'genres': genres,
        'description': description,
        'positionSeconds': positionSeconds,
        'durationSeconds': durationSeconds,
        'lastWatchedUtc': lastWatchedUtc.toIso8601String(),
        'lastMagnetUri': lastMagnetUri,
        'lastTorrentTitle': lastTorrentTitle,
        'lastQualityLabel': lastQualityLabel,
        'isCompleted': isCompleted,
      };

  factory WatchHistoryEntry.fromJson(Map<String, dynamic> json) =>
      WatchHistoryEntry(
        key: (json['key'] ?? '').toString(),
        imdbId: (json['imdbId'] ?? '').toString(),
        type: (json['type'] ?? 'movie').toString(),
        title: (json['title'] ?? '').toString(),
        episodeTitle: json['episodeTitle']?.toString(),
        season: (json['season'] as num?)?.toInt(),
        episode: (json['episode'] as num?)?.toInt(),
        poster: json['poster']?.toString(),
        rating: json['rating']?.toString(),
        year: json['year']?.toString(),
        runtime: json['runtime']?.toString(),
        genres: (json['genres'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        description: json['description']?.toString(),
        positionSeconds: (json['positionSeconds'] as num?)?.toDouble() ?? 0,
        durationSeconds: (json['durationSeconds'] as num?)?.toDouble() ?? 0,
        lastWatchedUtc:
            DateTime.tryParse((json['lastWatchedUtc'] ?? '').toString()) ??
                DateTime.now().toUtc(),
        lastMagnetUri: json['lastMagnetUri']?.toString(),
        lastTorrentTitle: json['lastTorrentTitle']?.toString(),
        lastQualityLabel: json['lastQualityLabel']?.toString(),
        isCompleted: json['isCompleted'] == true,
      );
}

class RecentSearchMediaEntry {
  const RecentSearchMediaEntry({
    required this.query,
    required this.imdbId,
    required this.type,
    required this.name,
    this.poster,
    this.rating,
    this.year,
    this.runtime,
    this.genres = const [],
    this.description,
    required this.searchedAtUtc,
  });

  final String query;
  final String imdbId;
  final String type;
  final String name;
  final String? poster;
  final String? rating;
  final String? year;
  final String? runtime;
  final List<String> genres;
  final String? description;
  final DateTime searchedAtUtc;

  Map<String, dynamic> toJson() => {
        'query': query,
        'imdbId': imdbId,
        'type': type,
        'name': name,
        'poster': poster,
        'rating': rating,
        'year': year,
        'runtime': runtime,
        'genres': genres,
        'description': description,
        'searchedAtUtc': searchedAtUtc.toIso8601String(),
      };

  factory RecentSearchMediaEntry.fromJson(Map<String, dynamic> json) =>
      RecentSearchMediaEntry(
        query: (json['query'] ?? '').toString(),
        imdbId: (json['imdbId'] ?? '').toString(),
        type: (json['type'] ?? 'movie').toString(),
        name: (json['name'] ?? '').toString(),
        poster: json['poster']?.toString(),
        rating: json['rating']?.toString(),
        year: json['year']?.toString(),
        runtime: json['runtime']?.toString(),
        genres: (json['genres'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        description: json['description']?.toString(),
        searchedAtUtc:
            DateTime.tryParse((json['searchedAtUtc'] ?? '').toString()) ??
                DateTime.now().toUtc(),
      );
}

class DownloadEntry {
  DownloadEntry({
    required this.id,
    required this.title,
    required this.magnetUri,
    this.sizeLabel = 'N/A',
    this.provider = 'Direct Magnet',
    this.seeds = 0,
    this.status = DownloadStatus.queued,
    required this.addedUtc,
    this.isStreamRequest = false,
  });

  final String id;
  final String title;
  final String magnetUri;
  final String sizeLabel;
  final String provider;
  final int seeds;
  DownloadStatus status;
  final DateTime addedUtc;
  final bool isStreamRequest;

  Map<String, dynamic> toJson() => {
        'id': id,
        'title': title,
        'magnetUri': magnetUri,
        'sizeLabel': sizeLabel,
        'provider': provider,
        'seeds': seeds,
        'status': status.name,
        'addedUtc': addedUtc.toIso8601String(),
        'isStreamRequest': isStreamRequest,
      };

  factory DownloadEntry.fromJson(Map<String, dynamic> json) => DownloadEntry(
        id: (json['id'] ?? '').toString(),
        title: (json['title'] ?? '').toString(),
        magnetUri: (json['magnetUri'] ?? '').toString(),
        sizeLabel: (json['sizeLabel'] ?? 'N/A').toString(),
        provider: (json['provider'] ?? 'Direct Magnet').toString(),
        seeds: (json['seeds'] as num?)?.toInt() ?? 0,
        status: DownloadStatus.values.firstWhere(
          (s) => s.name == json['status'],
          orElse: () => DownloadStatus.queued,
        ),
        addedUtc: DateTime.tryParse((json['addedUtc'] ?? '').toString()) ??
            DateTime.now().toUtc(),
        isStreamRequest: json['isStreamRequest'] == true,
      );
}

class StreamQualityCandidate {
  const StreamQualityCandidate({
    required this.result,
    required this.qualityLabel,
    required this.resolutionRank,
    required this.badgeDetail,
  });

  final TorrentResult result;
  final String qualityLabel;
  final int resolutionRank;
  final String badgeDetail;
}

class SearchResponse {
  const SearchResponse({
    required this.query,
    required this.totalRawHits,
    required this.results,
    required this.providerStats,
    this.media,
    required this.durationMs,
  });

  final String query;
  final int totalRawHits;
  final List<TorrentResult> results;
  final List<ProviderStat> providerStats;
  final MediaMetadata? media;
  final int durationMs;
}

class LibraryHomeCatalog {
  const LibraryHomeCatalog({
    required this.fromSearchHistory,
    required this.recommendedMovies,
    required this.recommendedSeries,
    required this.searchShelfTitle,
    required this.moviesShelfTitle,
    required this.seriesShelfTitle,
    this.activeMovieGenre,
    this.activeSeriesGenre,
  });

  final List<LibraryItem> fromSearchHistory;
  final List<LibraryItem> recommendedMovies;
  final List<LibraryItem> recommendedSeries;
  final String searchShelfTitle;
  final String moviesShelfTitle;
  final String seriesShelfTitle;
  final String? activeMovieGenre;
  final String? activeSeriesGenre;
}

class MediaQualityHelper {
  MediaQualityHelper._();

  static final RegExp _btihRegex =
      RegExp(r'btih:([A-Za-z0-9]{32,40})', caseSensitive: false);
  static final RegExp _uhdRegex =
      RegExp(r'\b(2160p|4k|uhd)\b', caseSensitive: false);
  static final RegExp _fhdRegex = RegExp(r'\b1080p\b', caseSensitive: false);
  static final RegExp _hdRegex = RegExp(r'\b720p\b', caseSensitive: false);
  static final RegExp _sdRegex = RegExp(r'\b(480p|576p|dvdrip|sd)\b',
      caseSensitive: false);
  static final RegExp _hdrRegex =
      RegExp(r'\b(hdr10\+?|hdr|dv|dovi|dolby\.?vision)\b', caseSensitive: false);
  static final RegExp _codecRegex =
      RegExp(r'\b(x265|hevc|h\.?265|x264|h\.?264|av1)\b', caseSensitive: false);

  static String? extractInfoHashKey(String? magnetUri) {
    if (magnetUri == null || magnetUri.isEmpty) return null;
    final match = _btihRegex.firstMatch(magnetUri);
    return match?.group(1)?.toLowerCase();
  }

  static String extractQualityBadge(String title) {
    if (_uhdRegex.hasMatch(title)) return '4K';
    if (_fhdRegex.hasMatch(title)) return '1080p';
    if (_hdRegex.hasMatch(title)) return '720p';
    if (_sdRegex.hasMatch(title)) return 'SD';
    return 'HD?';
  }

  static int resolutionRank(String title) {
    if (_uhdRegex.hasMatch(title)) return 4;
    if (_fhdRegex.hasMatch(title)) return 3;
    if (_hdRegex.hasMatch(title)) return 2;
    if (_sdRegex.hasMatch(title)) return 1;
    return 0;
  }

  static String describeCandidate(TorrentResult r) {
    final parts = <String>[
      extractQualityBadge(r.title),
      if (_hdrRegex.hasMatch(r.title)) 'HDR',
      if (_codecRegex.firstMatch(r.title)?.group(1) case final c?)
        c.toUpperCase().replaceAll('.', ''),
      if (r.sizeLabel != 'N/A') r.sizeLabel,
    ];
    return parts.join(' • ');
  }
}
