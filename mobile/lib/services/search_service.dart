import 'dart:async';
import 'dart:convert';

import 'package:html/dom.dart' as dom;
import 'package:html/parser.dart' as html_parser;
import 'package:http/http.dart' as http;

import '../models/torrent_models.dart';
import 'provider_config_service.dart';

/// Concurrent 11-source BitTorrent search, Cinemeta/TVMaze metadata dossiers,
/// speed tier estimation, and SSRF-allowlisted magnet resolution — driven
/// declaratively by `providers.json`.
class SearchService {
  SearchService({
    required this.configService,
    http.Client? httpClient,
  }) : _http = httpClient ?? http.Client();

  static const Duration providerTimeout = Duration(seconds: 6);
  static const Duration mediaTimeout = Duration(milliseconds: 3000);
  static const Duration cacheTtl = Duration(minutes: 10);
  static const int maxCacheEntries = 25;

  static const Map<String, String> _defaultHeaders = {
    'User-Agent':
        'Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36',
    'Accept-Language': 'en-US,en;q=0.9',
  };

  static final RegExp _hexHashRegex =
      RegExp(r'^[A-Fa-f0-9]{40}$|^[A-Za-z2-7]{32}$');
  static final RegExp _torrentioSeedsRegex =
      RegExp(r'👤\s*([\d,]+)');
  static final RegExp _torrentioSizeRegex =
      RegExp(r'💾\s*([\d.]+)\s*(TB|GB|MB|KB|TiB|GiB|MiB|KiB|B)', caseSensitive: false);
  static final RegExp _sizeRegex =
      RegExp(r'([\d.,]+)\s*(PB|TB|GB|MB|KB|PiB|TiB|GiB|MiB|KiB|B)\b', caseSensitive: false);
  static final RegExp _videoSignalRegex = RegExp(
    r'\b(2160p|1080p|720p|480p|4k|uhd|hdr|webrip|web-?dl|bluray|blu-?ray|bdrip|brrip|hdtv|x264|x265|hevc|av1|mkv|mp4|remux|yts|eztv|s\d{1,2}e\d{1,2}|season\s*\d+)\b',
    caseSensitive: false,
  );
  static final RegExp _audioSignalRegex =
      RegExp(r'\b(flac|mp3|aac|opus|wav|album|ost|soundtrack)\b', caseSensitive: false);
  static final RegExp _seriesSignalRegex = RegExp(
    r'\b(s\d{1,2}e\d{1,2}|s\d{1,2}\s*complete|season\s*\d+|complete\s*series|episode\s*\d+)\b',
    caseSensitive: false,
  );
  static final RegExp _nonVideoMediaRegex = RegExp(
    r'\b(pdf|epub|mobi|azw3|ebook|iso|dmg|exe|msi|apk|crack|keygen|repack|fitgirl|dodi|switch|ps4|ps5|xbox|flac|mp3|audiobook)\b',
    caseSensitive: false,
  );
  static final RegExp _hardNonStreamableExtRegex = RegExp(
    r'\.(iso|img|pdf|epub|mobi|zip|rar|7z|tar|gz|exe|msi|dmg|deb|rpm|apk|appimage)$',
    caseSensitive: false,
  );
  static final RegExp _nonStreamableKeywordRegex = RegExp(
    r'\b(repack|fitgirl|dodi|keygen|crack|patch|firmware|ubuntu|debian|fedora|archlinux|kali|windows\s*1[01]|ebook|audiobook|manga|comic)\b',
    caseSensitive: false,
  );
  static final RegExp _leadingGroupTagRegex = RegExp(r'^(\[[^\]]+\]\s*)+');
  static final RegExp _yearRegex = RegExp(r'\b(19|20)\d{2}\b');
  static final RegExp _nonAlnumRegex = RegExp(r'[^a-z0-9]+');
  static final RegExp _tokenRegex = RegExp(r'[a-z0-9]+');

  final ProviderConfigService configService;
  final http.Client _http;
  final Map<String, ({SearchResponse response, DateTime expiresAt})> _cache =
      {};

  ProvidersConfig get currentConfig => configService.activeConfig;

  void clearCache() => _cache.clear();

  static String buildMagnet(
    String infoHash,
    String title, [
    List<String>? trackers,
  ]) {
    final clean = infoHash.trim();
    final safeTitle = title.trim().isEmpty ? 'MyTorrent' : title.trim();
    final baseTrackers = trackers ?? const [];
    final tr =
        baseTrackers.map((t) => 'tr=${Uri.encodeQueryComponent(t)}').join('&');
    final dn = Uri.encodeQueryComponent(safeTitle);
    return tr.isEmpty
        ? 'magnet:?xt=urn:btih:$clean&dn=$dn'
        : 'magnet:?xt=urn:btih:$clean&dn=$dn&$tr';
  }

  static String humanizeSize(int bytes) {
    if (bytes <= 0) return 'N/A';
    const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
    var val = bytes.toDouble();
    var u = 0;
    while (val >= 1024 && u < units.length - 1) {
      val /= 1024;
      u++;
    }
    final decimals = u >= 2 ? 2 : 1;
    return '${val.toStringAsFixed(decimals)} ${units[u]}';
  }

  static int parseSizeToBytes(String raw) {
    final m = _sizeRegex.firstMatch(raw);
    if (m == null) return 0;
    final numStr = m.group(1)!.replaceAll(',', '');
    final value = double.tryParse(numStr);
    if (value == null || value <= 0) return 0;
    final unit = m.group(2)!.toUpperCase();
    final factor = switch (unit) {
      'PB' || 'PIB' => 1024 * 1024 * 1024 * 1024 * 1024,
      'TB' || 'TIB' => 1024 * 1024 * 1024 * 1024,
      'GB' || 'GIB' => 1024 * 1024 * 1024,
      'MB' || 'MIB' => 1024 * 1024,
      'KB' || 'KIB' => 1024,
      _ => 1,
    };
    return (value * factor).round();
  }

  static int countMagnetTrackers(String? magnetUri) {
    if (magnetUri == null || magnetUri.isEmpty) return 0;
    final qIdx = magnetUri.indexOf('?');
    if (qIdx < 0) return 0;
    final trackers = <String>{};
    for (final part in magnetUri.substring(qIdx + 1).split('&')) {
      if (part.toLowerCase().startsWith('tr=') && part.length > 3) {
        final decoded = Uri.decodeQueryComponent(part.substring(3)).trim();
        if (decoded.isNotEmpty) trackers.add(decoded.toLowerCase());
      }
    }
    return trackers.length;
  }

  static TorrentSpeedTier evaluateSpeedTier({
    required int seeds,
    required int peers,
    required int trackerCount,
    required bool hasDirectMagnet,
  }) {
    if (seeds <= 0) return TorrentSpeedTier.slow;
    final crowded = peers > (seeds * 5 > 40 ? seeds * 5 : 40);
    if ((seeds >= 40 && trackerCount >= 5 && !crowded) ||
        (seeds >= 100 && trackerCount >= 3)) {
      return TorrentSpeedTier.fast;
    }
    if ((seeds >= 10 && trackerCount >= 3) ||
        (seeds >= 25 && (trackerCount >= 1 || !hasDirectMagnet)) ||
        (seeds >= 5 && trackerCount >= 8 && !crowded)) {
      return TorrentSpeedTier.moderate;
    }
    return TorrentSpeedTier.slow;
  }

  static bool isLikelyStreamableTitle(
    String title, {
    String? provider,
    bool isExactMediaMatch = false,
  }) {
    final raw = title.trim();
    if (raw.isEmpty) return false;
    if (_hardNonStreamableExtRegex.hasMatch(raw)) return false;
    if (isExactMediaMatch) return true;
    final p = (provider ?? '').toLowerCase();
    if (p == 'subsplease' || p == 'eztv') return true;
    final hasMediaSignal =
        _videoSignalRegex.hasMatch(raw) || _audioSignalRegex.hasMatch(raw);
    if (_nonStreamableKeywordRegex.hasMatch(raw) && !hasMediaSignal) {
      return false;
    }
    return true;
  }

  static void applySpeedEstimate(TorrentResult item) {
    item.isLikelyStreamable = isLikelyStreamableTitle(
      item.title,
      provider: item.provider,
      isExactMediaMatch: item.isExactMatch,
    );
    final count = countMagnetTrackers(item.magnet);
    item.trackerCount = count;

    if (item.hasUnknownSeeds && item.seeds <= 0) {
      item.speedTier = TorrentSpeedTier.moderate;
      item.speedLabel = 'Unknown';
      item.speedDetail = count > 0
          ? '$count trackers • seeder count unindexed'
          : 'Seeder count unindexed';
      return;
    }

    final tier = evaluateSpeedTier(
      seeds: item.seeds,
      peers: item.peers,
      trackerCount: count,
      hasDirectMagnet: item.hasDirectMagnet,
    );
    item.speedTier = tier;
    item.speedLabel = switch (tier) {
      TorrentSpeedTier.fast => 'Fast',
      TorrentSpeedTier.moderate => 'Moderate',
      TorrentSpeedTier.slow => 'Slow',
    };
    item.speedDetail = item.hasDirectMagnet
        ? '${item.seeds} seeds • $count tracker${count == 1 ? '' : 's'}'
        : '${item.seeds} seeds • resolves on tap';
  }

  static String normalizeTitle(String input) => input
      .toLowerCase()
      .replaceAll(_nonAlnumRegex, ' ')
      .trim();

  static bool isAcceptableMediaMatch(String candidateName, String query) {
    final normC = normalizeTitle(candidateName);
    final normQ = normalizeTitle(query);
    if (normC.isEmpty || normQ.isEmpty) return false;
    if (normC == normQ || normC.contains(normQ) || normQ.contains(normC)) {
      return true;
    }
    final qTokens = _tokenRegex
        .allMatches(normQ)
        .map((m) => m.group(0)!)
        .where((t) => t.length > 1)
        .toSet();
    if (qTokens.isEmpty) return false;
    final cTokens = _tokenRegex
        .allMatches(normC)
        .map((m) => m.group(0)!)
        .toSet();
    final overlap = qTokens.intersection(cTokens).length;
    return overlap / qTokens.length >= 0.6;
  }

  static bool isTorrentMatchingMedia(String torrentTitle, MediaMetadata media) {
    final normMedia = normalizeTitle(media.name);
    if (normMedia.isEmpty) return false;
    final cleaned =
        torrentTitle.replaceAll(_leadingGroupTagRegex, '').trim();
    final normTorrent = normalizeTitle(cleaned);
    if (normTorrent != normMedia && !normTorrent.startsWith('$normMedia ')) {
      return false;
    }
    if (media.type == 'movie' && _seriesSignalRegex.hasMatch(torrentTitle)) {
      return false;
    }
    if (!_videoSignalRegex.hasMatch(torrentTitle) &&
        _nonVideoMediaRegex.hasMatch(torrentTitle)) {
      return false;
    }
    if (media.type == 'movie' && (media.year ?? '').isNotEmpty) {
      final my = _yearRegex.firstMatch(media.year!);
      final ty = _yearRegex.firstMatch(torrentTitle);
      if (my != null && ty != null) {
        final mYear = int.tryParse(my.group(0)!);
        final tYear = int.tryParse(ty.group(0)!);
        if (mYear != null && tYear != null && (mYear - tYear).abs() > 1) {
          return false;
        }
      }
    }
    return true;
  }

  static List<TorrentResult> partitionAndSortResults(
    List<TorrentResult> raw,
    MediaMetadata? media,
  ) {
    if (media != null) {
      for (final item in raw) {
        item.isExactMatch = isTorrentMatchingMedia(item.title, media);
        applySpeedEstimate(item);
      }
      final matched = raw.where((r) => r.isExactMatch).toList()
        ..sort((a, b) => b.seeds.compareTo(a.seeds));
      final rest = raw.where((r) => !r.isExactMatch).toList()
        ..sort((a, b) => b.seeds.compareTo(a.seeds));
      return [...matched, ...rest];
    }
    final copy = List<TorrentResult>.from(raw)
      ..sort((a, b) => b.seeds.compareTo(a.seeds));
    return copy;
  }

  /// Validates a detail-page URL against `providers.json` `allowedMagnetHosts`
  /// to protect against SSRF when resolving indirect magnet links (e.g., 1337x).
  bool isAllowedMagnetHost(String rawUrl) {
    final uri = Uri.tryParse(rawUrl.trim());
    if (uri == null || uri.scheme.toLowerCase() != 'https') return false;
    final host = uri.host.toLowerCase();
    return currentConfig.allowedMagnetHosts.any(
      (allowed) => host == allowed || host.endsWith('.$allowed'),
    );
  }

  Future<String> resolveMagnetLink(TorrentResult item) async {
    if (item.hasDirectMagnet) return item.magnet!;
    final desc = (item.descUrl ?? '').trim();
    if (desc.isEmpty) {
      throw StateError('No magnet or detail page URL available for this item.');
    }
    if (!isAllowedMagnetHost(desc)) {
      throw StateError('Blocked untrusted magnet resolution host: $desc');
    }
    final resp = await _http
        .get(Uri.parse(desc), headers: _defaultHeaders)
        .timeout(providerTimeout);
    if (resp.statusCode != 200) {
      throw StateError('Failed to load detail page (HTTP ${resp.statusCode}).');
    }
    final extracted = extractMagnetFromDetailHtml(
      resp.body,
      rawMagnetRegex: currentConfig.rawMagnetRegex,
    );
    if (extracted == null) {
      throw StateError('No magnet link found on provider detail page.');
    }
    item.magnet = extracted;
    applySpeedEstimate(item);
    return extracted;
  }

  static String? extractMagnetFromDetailHtml(
    String html, {
    String? rawMagnetRegex,
  }) {
    final doc = html_parser.parse(html);
    final anchor = doc.querySelector('a[href^="magnet:?xt=urn:btih:"]');
    final href = anchor?.attributes['href']?.trim();
    if (href != null && href.isNotEmpty) return href;

    final re = RegExp(
      rawMagnetRegex ?? r'''magnet:\?xt=urn:btih:[A-Za-z0-9]{32,40}[^"'\s<>]*''',
      caseSensitive: false,
    );
    final raw = re.firstMatch(html)?.group(0);
    if (raw != null && raw.isNotEmpty) {
      return raw.replaceAll('&amp;', '&');
    }
    return null;
  }

  Future<SearchResponse> searchProgressive(
    String rawQuery, {
    void Function(ProviderStat stat, List<TorrentResult> items)?
        onProviderCompleted,
    void Function(MediaMetadata? media)? onMediaResolved,
    bool bypassCache = false,
  }) async {
    final query = rawQuery.trim();
    if (query.isEmpty) {
      throw ArgumentError('Search query cannot be empty.');
    }

    final cacheKey = query.toLowerCase();
    if (!bypassCache) {
      final hit = _cache[cacheKey];
      if (hit != null && hit.expiresAt.isAfter(DateTime.now())) {
        return hit.response;
      }
    }

    final cfg = currentConfig;
    final sw = Stopwatch()..start();

    final mediaFuture = _prefetchMedia(query);
    final regularProviders =
        cfg.providers.where((p) => p.type != 'stremio').toList();
    final stremioProviders =
        cfg.providers.where((p) => p.type == 'stremio').toList();

    final regularFutures = regularProviders.map((provider) async {
      final pSw = Stopwatch()..start();
      try {
        final items = provider.type == 'json'
            ? await _runJsonProvider(provider, query, cfg.defaultTrackers)
            : await _runHtmlProvider(provider, query, cfg.defaultTrackers);
        pSw.stop();
        for (final item in items) {
          applySpeedEstimate(item);
        }
        final stat = ProviderStat(
          name: provider.name,
          status: items.isNotEmpty ? 'ok' : 'empty',
          count: items.length,
          durationMs: pSw.elapsedMilliseconds,
        );
        onProviderCompleted?.call(stat, items);
        return (stat: stat, items: items);
      } on TimeoutException {
        pSw.stop();
        final stat = ProviderStat(
          name: provider.name,
          status: 'timeout',
          count: 0,
          durationMs: pSw.elapsedMilliseconds,
          error: 'Timed out',
        );
        onProviderCompleted?.call(stat, const []);
        return (stat: stat, items: <TorrentResult>[]);
      } catch (e) {
        pSw.stop();
        final stat = ProviderStat(
          name: provider.name,
          status: 'error',
          count: 0,
          durationMs: pSw.elapsedMilliseconds,
          error: e.toString(),
        );
        onProviderCompleted?.call(stat, const []);
        return (stat: stat, items: <TorrentResult>[]);
      }
    }).toList();

    final stremioFuture = _runStremioFromPrefetch(
      stremioProviders,
      mediaFuture,
      cfg.defaultTrackers,
      onProviderCompleted,
    );

    final regularResults = await Future.wait(regularFutures);
    final stremioResults = await stremioFuture;
    final prefetched = await mediaFuture;

    final stats = <ProviderStat>[
      for (final r in regularResults) r.stat,
      for (final s in stremioResults) s.stat,
    ];
    final rawItems = <TorrentResult>[
      for (final r in regularResults) ...r.items,
      for (final s in stremioResults) ...s.items,
    ];
    rawItems.sort((a, b) => b.seeds.compareTo(a.seeds));

    final media = await _resolveMatchedMedia(prefetched, rawItems);
    onMediaResolved?.call(media);

    final partitioned = partitionAndSortResults(rawItems, media);
    sw.stop();

    final response = SearchResponse(
      query: query,
      totalRawHits: rawItems.length,
      results: partitioned,
      providerStats: stats,
      media: media,
      durationMs: sw.elapsedMilliseconds,
    );
    _putCache(cacheKey, response);
    return response;
  }

  Future<SearchResponse> searchForSpecificMedia(
    MediaMetadata media, {
    int? season,
    int? episode,
    String? queryOverride,
  }) async {
    final cfg = currentConfig;
    final sw = Stopwatch()..start();
    final query = (queryOverride != null && queryOverride.trim().isNotEmpty)
        ? queryOverride.trim()
        : (media.type == 'series' && season != null && episode != null)
            ? '${media.name} S${season.toString().padLeft(2, '0')}E${episode.toString().padLeft(2, '0')}'
            : media.name;

    final regularProviders =
        cfg.providers.where((p) => p.type != 'stremio').toList();
    final stremioProviders =
        cfg.providers.where((p) => p.type == 'stremio').toList();

    final regularFutures = regularProviders.map((provider) async {
      final pSw = Stopwatch()..start();
      try {
        final items = provider.type == 'json'
            ? await _runJsonProvider(provider, query, cfg.defaultTrackers)
            : await _runHtmlProvider(provider, query, cfg.defaultTrackers);
        pSw.stop();
        return (
          stat: ProviderStat(
            name: provider.name,
            status: items.isNotEmpty ? 'ok' : 'empty',
            count: items.length,
            durationMs: pSw.elapsedMilliseconds,
          ),
          items: items,
        );
      } catch (e) {
        pSw.stop();
        return (
          stat: ProviderStat(
            name: provider.name,
            status: 'error',
            count: 0,
            durationMs: pSw.elapsedMilliseconds,
            error: e.toString(),
          ),
          items: <TorrentResult>[],
        );
      }
    }).toList();

    final stremioFuture = _runStremioForExactMedia(
      stremioProviders,
      media.imdbId,
      media.type,
      season,
      episode,
      cfg.defaultTrackers,
    );

    final settled = await Future.wait(regularFutures);
    final stremio = await stremioFuture;

    final raw = <TorrentResult>[
      for (final r in settled) ...r.items,
      for (final s in stremio) ...s.items,
    ];
    final sorted = partitionAndSortResults(raw, media);
    sw.stop();

    return SearchResponse(
      query: query,
      totalRawHits: raw.length,
      results: sorted,
      providerStats: [
        for (final r in settled) r.stat,
        for (final s in stremio) s.stat,
      ],
      media: media,
      durationMs: sw.elapsedMilliseconds,
    );
  }

  // ─── Cinemeta & TVMaze Metadata APIs ─────────────────────────────────────

  Future<List<LibraryItem>> fetchCinemetaCatalog(
    String type, {
    String? genre,
    String? search,
    int skip = 0,
    String? sourceReason,
  }) async {
    final normalizedType = type.toLowerCase() == 'series' ? 'series' : 'movie';
    final String url;
    if (search != null && search.trim().isNotEmpty) {
      url =
          'https://v3-cinemeta.strem.io/catalog/$normalizedType/top/search=${Uri.encodeComponent(search.trim())}.json';
    } else if (genre != null && genre.trim().isNotEmpty) {
      final skipSeg = skip > 0 ? '&skip=$skip' : '';
      url =
          'https://v3-cinemeta.strem.io/catalog/$normalizedType/top/genre=${Uri.encodeComponent(genre.trim())}$skipSeg.json';
    } else {
      final skipSeg = skip > 0 ? '/skip=$skip' : '';
      url =
          'https://v3-cinemeta.strem.io/catalog/$normalizedType/top$skipSeg.json';
    }

    try {
      final resp = await _http
          .get(Uri.parse(url), headers: _defaultHeaders)
          .timeout(mediaTimeout);
      if (resp.statusCode != 200) return [];
      final decoded = jsonDecode(resp.body);
      if (decoded is! Map<String, dynamic>) return [];
      final metas = decoded['metas'];
      if (metas is! List) return [];
      return metas
          .whereType<Map<String, dynamic>>()
          .map((m) => _parseCinemetaItem(m, normalizedType, sourceReason))
          .where((item) => item.name.isNotEmpty)
          .toList();
    } catch (_) {
      return [];
    }
  }

  Future<LibraryItem?> fetchFullCinemetaItem(
    String type,
    String imdbId, {
    String? sourceReason,
  }) async {
    if (imdbId.trim().isEmpty || !imdbId.toLowerCase().startsWith('tt')) {
      return null;
    }
    final normalizedType = type.toLowerCase() == 'series' ? 'series' : 'movie';
    final url =
        'https://v3-cinemeta.strem.io/meta/$normalizedType/${Uri.encodeComponent(imdbId.trim())}.json';
    try {
      final resp = await _http
          .get(Uri.parse(url), headers: _defaultHeaders)
          .timeout(mediaTimeout);
      if (resp.statusCode != 200) return null;
      final decoded = jsonDecode(resp.body);
      if (decoded is! Map<String, dynamic>) return null;
      final meta = decoded['meta'];
      if (meta is! Map<String, dynamic>) return null;
      return _parseCinemetaItem(meta, normalizedType, sourceReason);
    } catch (_) {
      return null;
    }
  }

  Future<MediaMetadata?> _fetchTvMazeFallback(String query) async {
    final url =
        'https://api.tvmaze.com/singlesearch/shows?q=${Uri.encodeComponent(query)}';
    try {
      final resp = await _http
          .get(Uri.parse(url), headers: _defaultHeaders)
          .timeout(mediaTimeout);
      if (resp.statusCode != 200) return null;
      final data = jsonDecode(resp.body);
      if (data is! Map<String, dynamic>) return null;
      final name = (data['name'] ?? '').toString().trim();
      if (name.isEmpty) return null;
      final externals = data['externals'] as Map<String, dynamic>?;
      final image = data['image'] as Map<String, dynamic>?;
      final rating = data['rating'] as Map<String, dynamic>?;
      final summary = (data['summary'] ?? '')
          .toString()
          .replaceAll(RegExp(r'<[^>]+>'), '')
          .trim();
      final premiered = (data['premiered'] ?? '').toString();
      return MediaMetadata(
        imdbId: (externals?['imdb'] ?? '').toString(),
        type: 'series',
        name: name,
        poster: image?['medium']?.toString() ?? image?['original']?.toString(),
        background: image?['original']?.toString(),
        rating: rating?['average']?.toString(),
        year: premiered.length >= 4 ? premiered.substring(0, 4) : null,
        runtime: data['runtime'] != null ? '${data['runtime']} min' : null,
        genres: (data['genres'] as List<dynamic>? ?? const [])
            .map((e) => e.toString())
            .toList(),
        description: summary.isEmpty ? null : summary,
      );
    } catch (_) {
      return null;
    }
  }

  LibraryItem _parseCinemetaItem(
    Map<String, dynamic> m,
    String fallbackType,
    String? sourceReason,
  ) {
    final rawVideos = m['videos'];
    final episodes = <LibraryEpisodeInfo>[];
    if (rawVideos is List) {
      for (final v in rawVideos.whereType<Map<String, dynamic>>()) {
        episodes.add(LibraryEpisodeInfo.fromJson(v));
      }
      episodes.sort((a, b) {
        final sCmp = a.season.compareTo(b.season);
        return sCmp != 0 ? sCmp : a.episode.compareTo(b.episode);
      });
    }

    final rawRelease = (m['releaseInfo'] ?? m['year'] ?? '').toString();
    final genres = (m['genres'] as List<dynamic>? ??
            m['genre'] as List<dynamic>? ??
            const [])
        .map((e) => e.toString())
        .toList();

    return LibraryItem(
      imdbId: (m['imdb_id'] ?? m['id'] ?? '').toString(),
      type: (m['type'] ?? fallbackType).toString().toLowerCase(),
      name: (m['name'] ?? '').toString().trim(),
      poster: m['poster']?.toString(),
      background: m['background']?.toString(),
      rating: m['imdbRating']?.toString(),
      year: rawRelease.isEmpty ? null : rawRelease,
      runtime: m['runtime']?.toString(),
      genres: genres,
      director: (m['director'] as List<dynamic>? ?? const [])
          .map((e) => e.toString())
          .toList(),
      cast: (m['cast'] as List<dynamic>? ?? const [])
          .map((e) => e.toString())
          .toList(),
      description: m['description']?.toString(),
      country: m['country']?.toString(),
      episodes: episodes,
      sourceReason: sourceReason,
    );
  }

  Future<_PrefetchedMedia?> _prefetchMedia(String query) async {
    final cleaned = query.trim();
    if (cleaned.length < 2) return null;
    final results = await Future.wait([
      fetchCinemetaCatalog('movie', search: cleaned),
      fetchCinemetaCatalog('series', search: cleaned),
    ]);
    return _PrefetchedMedia(
      cleaned: cleaned,
      movie: results[0].isNotEmpty ? results[0].first : null,
      series: results[1].isNotEmpty ? results[1].first : null,
    );
  }

  Future<MediaMetadata?> _resolveMatchedMedia(
    _PrefetchedMedia? prefetched,
    List<TorrentResult> results,
  ) async {
    if (prefetched == null) return null;
    if (prefetched.movie == null && prefetched.series == null) return null;
    final sample = results.take(20).toList();
    if (sample.isEmpty) return null;

    final videoHits =
        sample.where((r) => _videoSignalRegex.hasMatch(r.title)).length;
    if (videoHits / sample.length < 0.25) return null;

    final seriesHits =
        sample.where((r) => _seriesSignalRegex.hasMatch(r.title)).length;
    final normQ = normalizeTitle(prefetched.cleaned);
    final movieExact = prefetched.movie != null &&
        normalizeTitle(prefetched.movie!.name) == normQ;
    final seriesExact = prefetched.series != null &&
        normalizeTitle(prefetched.series!.name) == normQ;
    final episodic =
        seriesHits >= 2 || _seriesSignalRegex.hasMatch(prefetched.cleaned);

    final LibraryItem? chosen;
    if (seriesExact && (!movieExact || episodic)) {
      chosen = prefetched.series;
    } else if (movieExact && !episodic) {
      chosen = prefetched.movie;
    } else if (episodic && prefetched.series != null) {
      chosen = prefetched.series;
    } else {
      chosen = prefetched.movie ?? prefetched.series;
    }
    if (chosen == null || !isAcceptableMediaMatch(chosen.name, prefetched.cleaned)) {
      return null;
    }

    final full = await fetchFullCinemetaItem(chosen.type, chosen.imdbId);
    if (full != null) return full.toMediaMetadata();
    if (chosen.isSeries) {
      final tv = await _fetchTvMazeFallback(prefetched.cleaned);
      if (tv != null) return tv;
    }
    return chosen.toMediaMetadata();
  }

  // ─── JSON / HTML / Stremio Provider Execution ─────────────────────────────

  Future<List<TorrentResult>> _runJsonProvider(
    ProviderDefinition provider,
    String rawQuery,
    List<String> trackers,
  ) async {
    final effectiveQuery = provider.queryTransform != null
        ? provider.queryTransform!.replaceAll('{{rawQuery}}', rawQuery)
        : rawQuery;
    final encoded = Uri.encodeQueryComponent(effectiveQuery);
    final url = (provider.urlTemplate ?? '').replaceAll('{{query}}', encoded);
    if (url.isEmpty) return [];

    final http.Response resp;
    if (provider.method == 'POST') {
      final bodyStr = jsonEncode(provider.bodyTemplate ?? const {})
          .replaceAll('{{rawQuery}}', _escapeJsonString(rawQuery))
          .replaceAll('{{query}}', encoded);
      resp = await _http
          .post(
            Uri.parse(url),
            headers: {..._defaultHeaders, 'Content-Type': 'application/json'},
            body: bodyStr,
          )
          .timeout(providerTimeout);
    } else {
      resp = await _http
          .get(Uri.parse(url), headers: _defaultHeaders)
          .timeout(providerTimeout);
    }
    if (resp.statusCode != 200) {
      throw StateError('HTTP ${resp.statusCode}');
    }
    final decoded = jsonDecode(resp.body);
    return parseJsonProviderDocument(decoded, provider, trackers);
  }

  static List<TorrentResult> parseJsonProviderDocument(
    dynamic root,
    ProviderDefinition provider,
    List<String> trackers,
  ) {
    final results = <TorrentResult>[];
    final fields = provider.jsonFields;

    if (provider.rootKind == 'objectMap' && root is Map<String, dynamic>) {
      root.forEach((key, val) {
        if (val is! Map<String, dynamic>) return;
        final expandKey = provider.expandArray;
        if (expandKey != null && val[expandKey] is List) {
          for (final child in (val[expandKey] as List).whereType<Map<String, dynamic>>()) {
            final item = _mapJsonEntry(
              parent: val,
              child: child,
              mapKey: key,
              fields: fields,
              provider: provider,
              trackers: trackers,
            );
            if (item != null) results.add(item);
          }
        }
      });
      return results;
    }

    final itemsNode = _readPath(root, provider.itemsPath ?? '');
    if (itemsNode is! List) return results;

    for (final raw in itemsNode.whereType<Map<String, dynamic>>()) {
      if (_shouldSkip(raw, provider.skipWhen)) continue;
      final expandKey = provider.expandArray;
      if (expandKey != null && raw[expandKey] is List) {
        for (final child in (raw[expandKey] as List).whereType<Map<String, dynamic>>()) {
          final item = _mapJsonEntry(
            parent: raw,
            child: child,
            mapKey: '',
            fields: fields,
            provider: provider,
            trackers: trackers,
          );
          if (item != null) results.add(item);
        }
      } else {
        final item = _mapJsonEntry(
          parent: raw,
          child: null,
          mapKey: '',
          fields: fields,
          provider: provider,
          trackers: trackers,
        );
        if (item != null) results.add(item);
      }
    }
    return results;
  }

  static TorrentResult? _mapJsonEntry({
    required Map<String, dynamic> parent,
    required Map<String, dynamic>? child,
    required String mapKey,
    required Map<String, dynamic> fields,
    required ProviderDefinition provider,
    required List<String> trackers,
  }) {
    String lookup(String? spec) {
      if (spec == null || spec.isEmpty) return '';
      if (spec.startsWith('child.') && child != null) {
        return (child[spec.substring(6)] ?? '').toString();
      }
      return (parent[spec] ?? '').toString();
    }

    String interpolate(String template) {
      return template.replaceAllMapped(RegExp(r'\{\{([^}]+)\}\}'), (m) {
        final token = m.group(1)!.trim();
        if (token == 'key') return mapKey;
        if (token.startsWith('child.') && child != null) {
          return (child[token.substring(6)] ?? '').toString();
        }
        return (parent[token] ?? '').toString();
      });
    }

    final title = fields['titleTemplate'] is String
        ? interpolate(fields['titleTemplate'] as String).trim()
        : lookup(fields['title']?.toString()).trim();
    if (title.isEmpty) return null;

    final idRaw = fields['idTemplate'] is String
        ? interpolate(fields['idTemplate'] as String)
        : '${provider.idPrefix}-${lookup(fields['id']?.toString())}';

    var magnet = lookup(fields['magnet']?.toString()).trim();
    final infoHash = lookup(fields['infoHash']?.toString()).trim();
    if (magnet.isEmpty && infoHash.isNotEmpty) {
      magnet = buildMagnet(infoHash, title, trackers);
    }

    var sizeBytes = int.tryParse(lookup(fields['sizeBytes']?.toString())) ?? 0;
    if (sizeBytes == 0 &&
        fields['sizeBytesRegexFromMagnet'] is String &&
        magnet.isNotEmpty) {
      final re = RegExp(fields['sizeBytesRegexFromMagnet'] as String);
      final sm = re.firstMatch(magnet);
      if (sm != null) sizeBytes = int.tryParse(sm.group(1)!) ?? 0;
    }

    final seeds = int.tryParse(lookup(fields['seeds']?.toString())) ?? 0;
    final peers = int.tryParse(lookup(fields['peers']?.toString())) ?? 0;

    final timeRaw = lookup(fields['time']?.toString());
    final timeFormat = fields['timeFormat']?.toString() ?? '';
    var timeLabel = '';
    var publishedUnix = 0;
    if (timeRaw.isNotEmpty) {
      if (timeFormat == 'unix') {
        publishedUnix = int.tryParse(timeRaw) ?? 0;
        if (publishedUnix > 0) {
          final dt = DateTime.fromMillisecondsSinceEpoch(
            publishedUnix * 1000,
            isUtc: true,
          );
          timeLabel = dt.toIso8601String().substring(0, 10);
        }
      } else if (timeFormat == 'isoDatePrefix' && timeRaw.length >= 10) {
        timeLabel = timeRaw.substring(0, 10);
      } else {
        timeLabel = timeRaw;
      }
    }

    String? descUrl;
    if (fields['descTemplate'] is String) {
      final reqField = fields['descRequiredField']?.toString();
      if (reqField == null || lookup(reqField).isNotEmpty) {
        descUrl = interpolate(fields['descTemplate'] as String);
      }
    } else if (fields['desc'] != null) {
      final d = lookup(fields['desc'].toString());
      if (d.isNotEmpty) descUrl = d;
    }

    return TorrentResult(
      id: idRaw.isEmpty ? '${provider.idPrefix}-${title.hashCode}' : idRaw,
      title: title,
      provider: provider.name,
      magnet: magnet.isEmpty ? null : magnet,
      infoHash: infoHash.isEmpty ? null : infoHash,
      descUrl: descUrl,
      sizeBytes: sizeBytes,
      sizeLabel: humanizeSize(sizeBytes),
      seeds: seeds,
      peers: peers,
      hasUnknownSeeds: provider.hasUnknownSeeds,
      timeLabel: timeLabel,
      publishedUnix: publishedUnix,
    );
  }

  Future<List<TorrentResult>> _runHtmlProvider(
    ProviderDefinition provider,
    String rawQuery,
    List<String> trackers,
  ) async {
    final encoded = provider.queryMode == 'slug'
        ? Uri.encodeComponent(rawQuery.trim().replaceAll(RegExp(r'\s+'), '-'))
        : Uri.encodeQueryComponent(rawQuery.trim());
    final path = (provider.pathTemplate ?? '').replaceAll('{{query}}', encoded);
    final candidates =
        provider.mirrors.isNotEmpty ? provider.mirrors : [provider.baseUrl];

    Object? lastError;
    for (final mirror in candidates) {
      try {
        final fullUrl = '$mirror$path';
        final resp = await _http
            .get(Uri.parse(fullUrl), headers: _defaultHeaders)
            .timeout(providerTimeout);
        if (resp.statusCode != 200) {
          lastError = StateError('HTTP ${resp.statusCode}');
          continue;
        }
        return parseHtmlProviderDocument(resp.body, provider, mirror, trackers);
      } catch (e) {
        lastError = e;
      }
    }
    throw lastError ?? StateError('All mirrors failed for ${provider.name}');
  }

  static List<TorrentResult> parseHtmlProviderDocument(
    String html,
    ProviderDefinition provider,
    String activeBaseUrl,
    List<String> trackers,
  ) {
    final rowSel = provider.rowSelector ?? '';
    if (rowSel.isEmpty) return [];
    final doc = html_parser.parse(html);
    final rows = _safeQueryAll(doc, rowSel);
    final results = <TorrentResult>[];

    for (var i = provider.skipRows; i < rows.length; i++) {
      final row = rows[i];
      final title = _extractHtmlField(row, provider.htmlFields['title'], activeBaseUrl);
      if (title.isEmpty) continue;

      var magnet = _extractHtmlField(row, provider.htmlFields['magnet'], activeBaseUrl);
      final infoHash = _extractHtmlField(row, provider.htmlFields['infoHash'], activeBaseUrl);
      if (magnet.isEmpty && infoHash.isNotEmpty) {
        magnet = buildMagnet(infoHash, title, trackers);
      }
      final desc = _extractHtmlField(row, provider.htmlFields['desc'], activeBaseUrl);
      final sizeRaw = _extractHtmlField(row, provider.htmlFields['size'], activeBaseUrl);
      final sizeBytes = parseSizeToBytes(sizeRaw);
      final seedsRaw = _extractHtmlField(row, provider.htmlFields['seeds'], activeBaseUrl)
          .replaceAll(',', '');
      final peersRaw = _extractHtmlField(row, provider.htmlFields['peers'], activeBaseUrl)
          .replaceAll(',', '');
      final timeRaw = _extractHtmlField(row, provider.htmlFields['time'], activeBaseUrl);

      results.add(
        TorrentResult(
          id: '${provider.idPrefix}-$i-${title.hashCode}',
          title: title,
          provider: provider.name,
          magnet: magnet.isEmpty ? null : magnet,
          infoHash: infoHash.isEmpty ? null : infoHash,
          descUrl: desc.isEmpty ? null : desc,
          sizeBytes: sizeBytes,
          sizeLabel: sizeBytes > 0 ? humanizeSize(sizeBytes) : (sizeRaw.isEmpty ? 'N/A' : sizeRaw),
          seeds: int.tryParse(RegExp(r'\d+').firstMatch(seedsRaw)?.group(0) ?? '') ?? 0,
          peers: int.tryParse(RegExp(r'\d+').firstMatch(peersRaw)?.group(0) ?? '') ?? 0,
          hasUnknownSeeds: provider.hasUnknownSeeds,
          timeLabel: timeRaw,
        ),
      );
    }
    return results;
  }

  static List<dom.Element> _safeQueryAll(dynamic node, String selector) {
    try {
      return node.querySelectorAll(selector) as List<dom.Element>;
    } catch (_) {
      // Fallback for CSS pseudo-selectors unsupported by `package:html` (e.g., `:not(.comments)`)
      final cleaned = selector.replaceAll(RegExp(r':not\([^)]+\)'), '');
      try {
        final list = node.querySelectorAll(cleaned) as List<dom.Element>;
        if (selector.contains(':not(.comments)')) {
          return list.where((e) => !e.classes.contains('comments')).toList();
        }
        return list;
      } catch (_) {
        return const [];
      }
    }
  }

  static String _extractHtmlField(
    dom.Element row,
    HtmlFieldRule? rule,
    String baseUrl,
  ) {
    if (rule == null || rule.selector.isEmpty) return '';
    final matches = _safeQueryAll(row, rule.selector);
    if (matches.isEmpty) return '';
    final idx = rule.eq == null
        ? 0
        : (rule.eq! < 0 ? matches.length + rule.eq! : rule.eq!);
    if (idx < 0 || idx >= matches.length) return '';
    var el = matches[idx];
    if (rule.removeSelector != null && rule.removeSelector!.isNotEmpty) {
      el = el.clone(true);
      for (final rem in _safeQueryAll(el, rule.removeSelector!)) {
        rem.remove();
      }
    }
    var val = rule.attr != null && rule.attr!.isNotEmpty
        ? (el.attributes[rule.attr!] ?? '')
        : el.text;
    val = val.replaceAll(RegExp(r'\s+'), ' ').trim();
    if (rule.resolveUrl && val.isNotEmpty && !val.startsWith('http')) {
      val = Uri.parse(baseUrl).resolve(val).toString();
    }
    if (rule.splitBefore != null && rule.splitBefore!.isNotEmpty) {
      val = val.split(rule.splitBefore!).first.trim();
    }
    if (rule.regex != null && rule.regex!.isNotEmpty) {
      final m = RegExp(rule.regex!).firstMatch(val);
      if (m == null) return '';
      val = m.group(rule.regexGroup ?? 0) ?? '';
    }
    if (rule.slice != null && rule.slice! > 0 && val.length > rule.slice!) {
      val = val.substring(0, rule.slice!);
    }
    return val.trim();
  }

  Future<List<({ProviderStat stat, List<TorrentResult> items})>>
      _runStremioFromPrefetch(
    List<ProviderDefinition> providers,
    Future<_PrefetchedMedia?> mediaFuture,
    List<String> trackers,
    void Function(ProviderStat stat, List<TorrentResult> items)?
        onProviderCompleted,
  ) async {
    if (providers.isEmpty) return [];
    final prefetched = await mediaFuture;
    if (prefetched == null) return [];
    final ids = <(String type, String id)>[
      if (prefetched.movie != null &&
          prefetched.movie!.imdbId.toLowerCase().startsWith('tt'))
        ('movie', prefetched.movie!.imdbId),
      if (prefetched.series != null &&
          prefetched.series!.imdbId.toLowerCase().startsWith('tt'))
        ('series', prefetched.series!.imdbId),
    ];
    if (ids.isEmpty) return [];

    final out = <({ProviderStat stat, List<TorrentResult> items})>[];
    for (final provider in providers) {
      final pSw = Stopwatch()..start();
      final merged = <TorrentResult>[];
      final seen = <String>{};
      for (final entry in ids) {
        final tmpl = entry.$1 == 'series'
            ? provider.seriesUrlTemplate
            : provider.movieUrlTemplate;
        if (tmpl == null || tmpl.isEmpty) continue;
        final url =
            tmpl.replaceAll('{{imdbId}}', Uri.encodeComponent(entry.$2));
        try {
          final resp = await _http
              .get(Uri.parse(url), headers: _defaultHeaders)
              .timeout(providerTimeout);
          if (resp.statusCode != 200) continue;
          final parsed = parseTorrentioStreamsJson(
            jsonDecode(resp.body),
            trackers: trackers,
            providerName: provider.name,
            idPrefix: provider.idPrefix,
          );
          for (final item in parsed) {
            if (seen.add(item.id)) {
              applySpeedEstimate(item);
              merged.add(item);
            }
          }
        } catch (_) {
          // Non-fatal; other endpoints/providers continue.
        }
      }
      pSw.stop();
      final stat = ProviderStat(
        name: provider.name,
        status: merged.isNotEmpty ? 'ok' : 'empty',
        count: merged.length,
        durationMs: pSw.elapsedMilliseconds,
      );
      onProviderCompleted?.call(stat, merged);
      out.add((stat: stat, items: merged));
    }
    return out;
  }

  Future<List<({ProviderStat stat, List<TorrentResult> items})>>
      _runStremioForExactMedia(
    List<ProviderDefinition> providers,
    String imdbId,
    String mediaType,
    int? season,
    int? episode,
    List<String> trackers,
  ) async {
    if (providers.isEmpty || !imdbId.toLowerCase().startsWith('tt')) return [];
    final isSeries = mediaType.toLowerCase() == 'series';
    final out = <({ProviderStat stat, List<TorrentResult> items})>[];
    for (final provider in providers) {
      var tmpl =
          isSeries ? provider.seriesUrlTemplate : provider.movieUrlTemplate;
      if (tmpl == null || tmpl.isEmpty) continue;
      tmpl = tmpl.replaceAll('{{imdbId}}', Uri.encodeComponent(imdbId));
      if (isSeries && season != null && episode != null) {
        tmpl = tmpl.replaceAll(':1:1.json', ':$season:$episode.json');
      }
      final pSw = Stopwatch()..start();
      try {
        final resp = await _http
            .get(Uri.parse(tmpl), headers: _defaultHeaders)
            .timeout(providerTimeout);
        if (resp.statusCode != 200) throw StateError('HTTP ${resp.statusCode}');
        final items = parseTorrentioStreamsJson(
          jsonDecode(resp.body),
          trackers: trackers,
          providerName: provider.name,
          idPrefix: provider.idPrefix,
        );
        for (final item in items) {
          applySpeedEstimate(item);
        }
        pSw.stop();
        out.add((
          stat: ProviderStat(
            name: provider.name,
            status: items.isNotEmpty ? 'ok' : 'empty',
            count: items.length,
            durationMs: pSw.elapsedMilliseconds,
          ),
          items: items,
        ));
      } catch (e) {
        pSw.stop();
        out.add((
          stat: ProviderStat(
            name: provider.name,
            status: 'error',
            count: 0,
            durationMs: pSw.elapsedMilliseconds,
            error: e.toString(),
          ),
          items: const [],
        ));
      }
    }
    return out;
  }

  static List<TorrentResult> parseTorrentioStreamsJson(
    dynamic root, {
    List<String> trackers = const [],
    String providerName = 'Torrentio',
    String idPrefix = 'torrentio',
  }) {
    if (root is! Map<String, dynamic>) return [];
    final streams = root['streams'];
    if (streams is! List) return [];
    final results = <TorrentResult>[];
    final seenHashes = <String>{};

    for (final s in streams.whereType<Map<String, dynamic>>()) {
      final hash = (s['infoHash'] ?? '').toString().trim();
      if (!_hexHashRegex.hasMatch(hash)) continue;
      if (!seenHashes.add(hash.toLowerCase())) continue;

      final block = (s['title'] ?? '').toString();
      final lines = block
          .split('\n')
          .map((l) => l.trim())
          .where((l) => l.isNotEmpty)
          .toList();
      final hints = s['behaviorHints'] as Map<String, dynamic>?;
      final title = lines.isNotEmpty
          ? lines.first
          : (hints?['filename'] ?? '').toString().trim();
      if (title.isEmpty) continue;

      final seedsStr = _torrentioSeedsRegex.firstMatch(block)?.group(1) ?? '0';
      final seeds = int.tryParse(seedsStr.replaceAll(',', '')) ?? 0;

      var sizeBytes = 0;
      final sizeMatch = _torrentioSizeRegex.firstMatch(block);
      if (sizeMatch != null) {
        sizeBytes = parseSizeToBytes('${sizeMatch.group(1)} ${sizeMatch.group(2)}');
      }

      final fileIdx = (s['fileIdx'] as num?)?.toInt() ??
          (hints?['fileIdx'] as num?)?.toInt();

      results.add(
        TorrentResult(
          id: '$idPrefix-${hash.toLowerCase()}',
          title: title,
          provider: providerName,
          magnet: buildMagnet(hash, title, trackers),
          infoHash: hash.toLowerCase(),
          sizeBytes: sizeBytes,
          sizeLabel: humanizeSize(sizeBytes),
          seeds: seeds,
          peers: 0,
          preferredFileIndex: fileIdx,
        ),
      );
    }
    return results;
  }

  static dynamic _readPath(dynamic root, String path) {
    if (path.isEmpty) return root;
    var cur = root;
    for (final part in path.split('.')) {
      if (cur is Map<String, dynamic> && cur.containsKey(part)) {
        cur = cur[part];
      } else {
        return null;
      }
    }
    return cur;
  }

  static bool _shouldSkip(Map<String, dynamic> obj, List<ProviderSkipRule> rules) {
    for (final rule in rules) {
      if ((obj[rule.field] ?? '').toString() == rule.equals) return true;
    }
    return false;
  }

  static String _escapeJsonString(String raw) =>
      raw.replaceAll('\\', '\\\\').replaceAll('"', '\\"');

  void _putCache(String key, SearchResponse response) {
    if (_cache.length >= maxCacheEntries) {
      _cache.remove(_cache.keys.first);
    }
    _cache[key] = (
      response: response,
      expiresAt: DateTime.now().add(cacheTtl),
    );
  }
}

class _PrefetchedMedia {
  const _PrefetchedMedia({
    required this.cleaned,
    this.movie,
    this.series,
  });

  final String cleaned;
  final LibraryItem? movie;
  final LibraryItem? series;
}
