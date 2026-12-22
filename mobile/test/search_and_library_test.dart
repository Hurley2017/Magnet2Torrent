import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:mytorrent_mobile/models/torrent_models.dart';
import 'package:mytorrent_mobile/services/library_service.dart';
import 'package:mytorrent_mobile/services/provider_config_service.dart';
import 'package:mytorrent_mobile/services/search_service.dart';
import 'package:mytorrent_mobile/services/settings_service.dart';
import 'package:mytorrent_mobile/widgets/procedural_poster.dart';
import 'package:shared_preferences/shared_preferences.dart';

void main() {
  late String providersJson;

  setUpAll(() {
    providersJson = File('assets/providers.json').readAsStringSync();
  });

  setUp(() {
    SharedPreferences.setMockInitialValues({});
  });

  test('ProvidersConfig parses all 11 bundled providers', () {
    final cfg = ProvidersConfig.tryParse(providersJson);
    expect(cfg, isNotNull);
    expect(cfg!.providers.length, 11);
    expect(cfg.allowedMagnetHosts, contains('1337x.to'));
    expect(cfg.defaultTrackers, isNotEmpty);
  });

  test('SearchService parses Torrentio streams and deduplicates by hash', () {
    final parsed = SearchService.parseTorrentioStreamsJson(
      {
        'streams': [
          {
            'infoHash': '0123456789abcdef0123456789abcdef01234567',
            'title': 'Big Buck Bunny 2160p HDR\n👤 142 💾 4.20 GB ⚙️ YTS',
            'fileIdx': 0,
          },
          {
            'infoHash': '0123456789ABCDEF0123456789ABCDEF01234567',
            'title': 'Duplicate hash entry',
          },
          {
            'infoHash': 'not-a-valid-hash',
            'title': 'Should be skipped',
          },
        ],
      },
      trackers: const ['udp://tracker.opentrackr.org:1337/announce'],
    );
    expect(parsed.length, 1);
    expect(parsed.first.seeds, 142);
    expect(parsed.first.qualityBadge, '4K');
    expect(parsed.first.preferredFileIndex, 0);
    expect(parsed.first.magnet, contains('urn:btih:0123456789abcdef0123456789abcdef01234567'));
  });

  test('SearchService parses HTML provider document (Nyaa) safely', () {
    final cfg = ProvidersConfig.tryParse(providersJson)!;
    final nyaa = cfg.providers.firstWhere((p) => p.name == 'Nyaa');
    const html = '''
      <table class="torrent-list">
        <tbody>
          <tr>
            <td>Cat</td>
            <td>
              <a class="comments" href="/view/1#comments">5</a>
              <a href="/view/1">Sintel 1080p BluRay x264</a>
            </td>
            <td><a href="magnet:?xt=urn:btih:abcdef0123456789abcdef0123456789abcdef01">dl</a></td>
            <td>1.2 GiB</td>
            <td>2026-10-01 12:00</td>
            <td>88</td>
            <td>12</td>
          </tr>
        </tbody>
      </table>
    ''';
    final items = SearchService.parseHtmlProviderDocument(
      html,
      nyaa,
      'https://nyaa.si',
      cfg.defaultTrackers,
    );
    expect(items.length, 1);
    expect(items.first.title, 'Sintel 1080p BluRay x264');
    expect(items.first.seeds, 88);
    expect(items.first.peers, 12);
    expect(items.first.timeLabel, '2026-10-01');
  });

  test('SearchService SSRF allowlist rejects untrusted magnet host', () async {
    final settings = await SettingsService.create();
    final configSvc = ProviderConfigService(
      settingsService: settings,
      httpClient: MockClient((_) async => http.Response('', 200)),
    );
    await configSvc.initialize(bundledJsonOverride: providersJson);
    final searchSvc = SearchService(configService: configSvc);

    expect(searchSvc.isAllowedMagnetHost('https://1337x.to/torrent/1/test/'), isTrue);
    expect(searchSvc.isAllowedMagnetHost('https://127.0.0.1/secret'), isFalse);
    expect(searchSvc.isAllowedMagnetHost('http://1337x.to/torrent/1/test/'), isFalse);
    expect(searchSvc.isAllowedMagnetHost('https://evil.example/page'), isFalse);

    final untrusted = TorrentResult(
      id: 'x',
      title: 'Test',
      provider: '1337x',
      descUrl: 'https://evil.example/page',
    );
    expect(
      () => searchSvc.resolveMagnetLink(untrusted),
      throwsA(isA<StateError>()),
    );
  });

  test('LibraryService persists watchlist, history, and sorts candidates by highest seeders', () async {
    final settings = await SettingsService.create();
    final configSvc = ProviderConfigService(settingsService: settings);
    await configSvc.initialize(bundledJsonOverride: providersJson);
    final searchSvc = SearchService(
      configService: configSvc,
      httpClient: MockClient((_) async => http.Response(jsonEncode({'metas': []}), 200)),
    );
    final lib = LibraryService(settingsService: settings, searchService: searchSvc);

    final item = LibraryItem(
      imdbId: 'tt0133093',
      type: 'movie',
      name: 'The Matrix',
      year: '1999',
      genres: ['Sci-Fi', 'Action'],
    );
    expect(await lib.toggleWatchlist(item), isTrue);
    expect(lib.isInWatchlist('tt0133093'), isTrue);
    expect(await lib.toggleWatchlist(item), isFalse);
    expect(lib.isInWatchlist('tt0133093'), isFalse);

    await lib.recordWatchProgress(
      item: item,
      positionSeconds: 120,
      durationSeconds: 600,
      qualityLabel: '1080p',
    );
    final recent = lib.getRecentlyWatched();
    expect(recent.length, 1);
    expect(recent.first.progressFraction, closeTo(0.2, 0.001));
    expect(recent.first.timestampBadgeLine, '02:00 / 10:00');

    final candidates = LibraryService.buildSeederFirstCandidates(
      [
        TorrentResult(
          id: '4k',
          title: 'The Matrix 1999 2160p BluRay x265',
          provider: 'YTS',
          magnet: 'magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa',
          seeds: 15,
          sizeBytes: 12 * 1024 * 1024 * 1024,
          sizeLabel: '12.00 GB',
        ),
        TorrentResult(
          id: '1080',
          title: 'The Matrix 1999 1080p BluRay x264',
          provider: 'ThePirateBay',
          magnet: 'magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb',
          seeds: 240,
          sizeBytes: 2 * 1024 * 1024 * 1024,
          sizeLabel: '2.00 GB',
        ),
      ],
      item.toMediaMetadata(),
    );
    expect(candidates.first.result.id, '1080');
    expect(candidates.first.result.seeds, 240);
  });

  test('ProceduralCoverGenerator skips leading articles and is deterministic', () {
    final a = ProceduralCoverGenerator.create(title: 'The Matrix', imdbId: 'tt0133093');
    final b = ProceduralCoverGenerator.create(title: 'The Matrix', imdbId: 'tt0133093');
    expect(a.monogram, 'MA');
    expect(a.noticeText, 'Cover is not available');
    expect(a.bgTop, b.bgTop);
    expect(a.rotationRadians, b.rotationRadians);

    final twoWords = ProceduralCoverGenerator.create(title: 'Blade Runner');
    expect(twoWords.monogram, 'BR');
  });
}
