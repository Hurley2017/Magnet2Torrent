# MyTorrent Android (Flutter Port — v0.1)

A Flutter port of **MyTorrent** bringing the **v4.3.0 Dark Cinema UI**, IMDb-backed Library, and 11-source OTA-driven BitTorrent search experience to Android.

> [!NOTE]
> This initial v0.1 port focuses on **UI/UX parity, provider parity, Cinemeta Library & Search, OTA `providers.json`, and clean engine boundaries**. Embedded P2P torrenting (`jlibtorrent` or `anacrolix/torrent` via `gomobile`) and in-app `libmpv` video playback (`media_kit`) are abstracted behind `TorrentEngine` (`lib/services/torrent_engine.dart`) so they can be plugged in cleanly without reworking the UI.

## What's Included in v0.1

- **Dark Cinema Theme (`lib/theme/app_theme.dart`)**: Exact v4.3.0 design tokens (`#0A0A0C` canvas, `#111114` rail, `#141418` cards, `#E11D48` crimson accent, `#FDE047` rating badges).
- **Library (`lib/screens/library_screen.dart`)**:
  - Header with **Movies / Series** segmented toggle and IMDb catalog filter bar
  - **Featured Spotlight** hero banner with quick **Stream / Get** and Watchlist actions
  - **Continue Watching** (crimson progress bar, resume play button, timestamp) and **Watchlist**
  - Search-history-seeded **Recommended Based on Your Searches**
  - Infinite vertical-scrolling catalog grid with true 2:3 `PosterCard` tiles
  - Deterministic **Procedural Fallback Covers** (`lib/widgets/procedural_poster.dart`) with `"Cover is not available"` notice whenever artwork is missing or fails to load
  - **Title Detail Sheet** (`lib/widgets/title_detail_sheet.dart`) with Season/Episode picker and **seeder-first torrent list** across all qualities, resolutions, and sizes + **Stream**, **Download**, and **Copy Magnet** buttons
- **11-Source Progressive Search (`lib/services/search_service.dart`, `assets/providers.json`)**:
  - Concurrent JSON, HTML (`package:html`), and Stremio/Torrentio scraping across all 11 providers
  - Cinemeta + TVMaze automatic Media Dossiers
  - Exact-match partitioning, quality chips (`All`, `4K`, `1080p`, `720p`), provider chips, inline keyword filter, and sort selector (`Best Match`, `Seeds`, `Size`, `Speed`)
  - SSRF allowlist validation (`allowedMagnetHosts`) when resolving indirect magnets (e.g., `1337x`)
- **OTA Provider Updates (`lib/services/provider_config_service.dart`)**: User-confirmed remote check against `https://magnet2torrent-iota.vercel.app/providers.json` (with GitHub Raw fallback) and cached hot-reload.
- **Downloads & External Client Handoff (`lib/screens/downloads_screen.dart`, `lib/services/torrent_engine.dart`)**:
  - Tracks queued & handed-off magnet transfers with `Add Magnet` dialog, status filters, copy, and re-open actions
  - Uses Android `magnet:?` intents (`url_launcher`) via `ExternalIntentTorrentEngine`
  - Ships `NativeBridgeTorrentEngineStub` (`MethodChannel('com.mytorrent.mobile/torrent_engine')`) ready for native engine integration
- **Legal Consent Gate & Settings**: P2P-only consent screen on first launch, OTA update controls, history reset, and legal advisory.

## Directory Layout

```
mobile/
  assets/
    providers.json         # Synced copy of web/public/providers.json
    icon.png
  lib/
    main.dart
    theme/app_theme.dart
    models/torrent_models.dart
    services/
      provider_config_service.dart
      search_service.dart
      library_service.dart
      settings_service.dart
      torrent_engine.dart
    state/app_state.dart
    widgets/
      consent_dialog.dart
      poster_card.dart
      procedural_poster.dart
      spotlight_banner.dart
      title_detail_sheet.dart
    screens/
      home_shell.dart
      library_screen.dart
      search_screen.dart
      downloads_screen.dart
      settings_screen.dart
  test/
    search_and_library_test.dart
    widget_test.dart
```

## Run & Test

```bash
cd mobile
flutter pub get
flutter analyze
flutter test
flutter build apk --debug
```

## Suggested Next Milestones (for Review & Guidance)

1. **Embedded BitTorrent Engine**: Implement `TorrentEngine` via `jlibtorrent` (Kotlin plugin) or `anacrolix/torrent` (`gomobile` `.aar`) with foreground service notifications and scoped storage download location picker.
2. **In-App Streaming Player**: Integrate `media_kit` (`libmpv`) consuming sequential piece ranges from a loopback HTTP server (mirroring `FastStreamingPieceRequester` + `TorrentMediaHttpServer` in `desktop/MyTorrent.Core`), persisting exact watch timestamps back into `LibraryService.recordWatchProgress`.
3. **Architecture & Polish**: State management choice (`Riverpod` / `Bloc` vs `ChangeNotifier`), disk image caching (`cached_network_image`), `Marquee` title animation on long titles, `go_router` deep links for `magnet:?` / `.torrent` Android intent filters, and adaptive tablet/foldable layouts.
4. **CI / APK Releases**: Add a GitHub Actions Android build workflow (`.github/workflows/android.yml`) to run `flutter analyze`, `flutter test`, and upload signed APK/AAB artifacts alongside desktop releases.
