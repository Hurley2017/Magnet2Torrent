import 'dart:convert';
import 'dart:io';

import 'package:material_ui/material_ui.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:mytorrent_mobile/main.dart';
import 'package:mytorrent_mobile/services/library_service.dart';
import 'package:mytorrent_mobile/services/provider_config_service.dart';
import 'package:mytorrent_mobile/services/search_service.dart';
import 'package:mytorrent_mobile/services/settings_service.dart';
import 'package:mytorrent_mobile/services/torrent_engine.dart';
import 'package:mytorrent_mobile/state/app_state.dart';
import 'package:mytorrent_mobile/widgets/procedural_poster.dart';
import 'package:shared_preferences/shared_preferences.dart';

class _FakeEngine implements TorrentEngine {
  @override
  String get engineName => 'Fake Test Engine';

  @override
  bool get supportsEmbeddedStreaming => false;

  @override
  Future<bool> startDownload({
    required String magnetUri,
    required String title,
  }) async =>
      true;

  @override
  Future<bool> startStream({
    required String magnetUri,
    required String title,
    int? fileIndex,
    double resumeSeconds = 0,
  }) async =>
      true;
}

void main() {
  testWidgets('Consent gate unlocks HomeShell and switches Movies/Series + tabs',
      (tester) async {
    SharedPreferences.setMockInitialValues({});
    final providersJson = File('assets/providers.json').readAsStringSync();
    final settings = await SettingsService.create();
    final mockHttp = MockClient((req) async {
      if (req.url.host == 'v3-cinemeta.strem.io') {
        return http.Response(
          jsonEncode({
            'metas': [
              {
                'id': 'tt0133093',
                'type': req.url.path.contains('/series/') ? 'series' : 'movie',
                'name': req.url.path.contains('/series/')
                    ? 'Sample Series'
                    : 'Sample Movie',
                'imdbRating': '8.7',
                'releaseInfo': '1999',
              },
            ],
          }),
          200,
        );
      }
      return http.Response('[]', 200);
    });

    final configSvc = ProviderConfigService(
      settingsService: settings,
      httpClient: mockHttp,
    );
    await configSvc.initialize(bundledJsonOverride: providersJson);

    final searchSvc = SearchService(
      configService: configSvc,
      httpClient: mockHttp,
    );
    final libSvc = LibraryService(
      settingsService: settings,
      searchService: searchSvc,
    );
    final appState = AppState(
      settingsService: settings,
      configService: configSvc,
      searchService: searchSvc,
      libraryService: libSvc,
      torrentEngine: _FakeEngine(),
    )..initialize();

    await tester.pumpWidget(MyTorrentApp(appState: appState));
    expect(find.text('Legal P2P Distribution Only'), findsOneWidget);

    await tester.tap(find.byType(Checkbox));
    await tester.pump();
    final acceptBtn = find.text('Accept Terms & Continue');
    await tester.ensureVisible(acceptBtn);
    await tester.pumpAndSettle();
    await tester.tap(acceptBtn);
    await tester.pumpAndSettle();

    expect(find.text('Library'), findsWidgets);
    expect(find.text('Movies'), findsOneWidget);
    expect(find.text('Series'), findsOneWidget);

    await tester.tap(find.text('Series'));
    await tester.pumpAndSettle();
    expect(find.text('Sample Series'), findsWidgets);

    await tester.tap(find.text('Search'));
    await tester.pumpAndSettle();
    expect(find.text('Public-Domain & Open-Source Starters'), findsOneWidget);

    await tester.tap(find.text('Downloads'));
    await tester.pumpAndSettle();
    expect(find.text('Add Magnet'), findsOneWidget);

    await tester.tap(find.text('Settings'));
    await tester.pumpAndSettle();
    expect(find.text('Provider Catalog (OTA)'), findsOneWidget);
  });

  testWidgets('ProceduralPoster displays fallback notice when cover is unavailable',
      (tester) async {
    await tester.pumpWidget(
      const MaterialApp(
        home: Scaffold(
          body: SizedBox(
            width: 160,
            height: 240,
            child: ProceduralPoster(title: 'The Matrix', imdbId: 'tt0133093'),
          ),
        ),
      ),
    );
    expect(find.text('MA'), findsOneWidget);
    expect(find.text('The Matrix'), findsOneWidget);
    expect(find.text('Cover is not available'), findsOneWidget);
  });
}
