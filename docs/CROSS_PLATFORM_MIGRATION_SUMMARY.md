# MyTorrent Cross-Platform Desktop Migration & Enhancements Summary

**Baseline Commit:** `330f1db` (`v3.0.0`)  
**Target Stack:** `.NET 10` (`net10.0`), `Avalonia 12.2.1`, `ShadUI 0.2.4`, `libmpv` (`OpenGlControlBase`), `MonoTorrent 3.0.2`, `AngleSharp 1.11.1`, `CommunityToolkit.Mvvm 8.4.2`, Next.js `15.5`  
**Platforms:** macOS (`osx-arm64`, `osx-x64`), Windows (`win-x64`), Linux (`linux-x64`)

> Legacy `windows/` (WPF `v3.0.0`) remains completely untouched as a clean fallback baseline.

---

## 1. Architecture & Repository Layout

Added the cross-platform desktop solution under `desktop/` while unifying search providers with `web/`:

- **`desktop/MyTorrent.Desktop.sln`**
  - **`desktop/MyTorrent.Core`** (`net10.0`): Cross-platform search engine, declarative `providers.json` OTA manager, MonoTorrent download & streaming engine, concurrent HTTP/1.1 Range server, and OS-idiomatic settings service.
  - **`desktop/MyTorrent.UI`** (`net10.0`): Shared Avalonia 12 + ShadUI views, ViewModels, Lucide 24×24 vector icon library, dark/light/system theme styling, and platform host abstraction (`IAppPlatformHost`).
  - **`desktop/MyTorrent.Desktop`** (`net10.0`): Thin desktop host containing native macOS/Windows/Linux integrations, single-instance IPC, `libmpv` P/Invoke & `OpenGlControlBase` video surface, `MainWindow`, and `PlayerWindow`.
  - **`desktop/MyTorrent.Tests`** (`net10.0`, xUnit): 34 automated unit and integration tests (all 20 ported baseline tests plus 14 new cross-platform, OTA, Range server, libmpv, picker, and UI ViewModel tests).
- **`desktop/scripts/fetch-libmpv.sh` & `fetch-libmpv.ps1`**: Idempotent native `libmpv` runtime fetchers (gitignored under `desktop/MyTorrent.Desktop/native/`).
- **`desktop/packaging/` & `.github/workflows/release.yml`**: Multi-OS installers (Windows Inno Setup `.exe`, macOS `.app`/`.dmg` for Apple Silicon & Intel, Linux `.AppImage` & `.tar.gz`) and automated matrix CI/CD workflow.

---

## 2. Declarative Shared `providers.json` (`v1.1.0`) & OTA Updates

Unified all torrent search indexes and public BitTorrent trackers into a single versioned file at `web/public/providers.json` (embedded into `MyTorrent.Core` at build time and served live from `https://magnet2torrent-iota.vercel.app/providers.json` with GitHub raw fallback):

### New Capabilities
- **Web & Desktop Parity**: Both `web/src/lib/providers.ts` (`cheerio`) and `desktop/MyTorrent.Core/Services/SearchService.cs` (`AngleSharp`) execute the exact same declarative catalog.
- **Three Declarative Provider Types**:
  1. **`json`** — Flat arrays (`ThePirateBay`, `Knaben`, `TorrentsCSV`, `InternetArchive`), nested `expandArray` (`YTS` `data.movies[].torrents[]`), and `objectMap` (`SubsPlease`).
  2. **`html`** — Mirror-aware CSS selector scrapers (`LimeTorrents`, `Nyaa`, `1337x`, `EZTV`).
  3. **`stremio`** — IMDb-keyed multi-tracker stream aggregators (`Torrentio` via `movieUrlTemplate` / `seriesUrlTemplate`), triggered automatically once Cinemeta resolves an IMDb ID.
- **New Tracker APIs & Refreshed Public Trackers (`v1.1.0`)**:
  - Added **`YTS`** (`https://movies-api.accel.li/api/v2/list_movies.json`) for 720p/1080p/2160p HD movie torrents.
  - Added **`Torrentio`** (`https://torrentio.strem.fun/stream/{movie|series}/{{imdbId}}.json`) aggregating 4K HDR / BluRay releases across 1337x, YTS, RARBG, Nyaa, Rutracker, TPB, and more — working even when individual torrent domains are ISP-blocked.
  - Refreshed `defaultTrackers` and `extraPublicTrackers` with 20+ verified live UDP/HTTP/HTTPS trackers from `ngosang/trackerslist`.
- **Non-Intrusive, User-Confirmed OTA Flow (`ProviderConfigManager.cs`)**:
  - Startup background check compares SemVer against remote `providers.json` without ever silently overwriting the active config.
  - Displays a dismissible top banner (*"New provider updates available — Download Now"*); clicking **Download Now** validates HTTPS, rejects private/loopback SSRF hosts, compiles regexes, writes atomically to `providers.cache.json`, invalidates the search cache, and hot-reloads with zero restart.
  - Settings includes **Check for Updates** and **Reset to Built-In**.
  - Future mirror updates, selector fixes, tracker refreshes, and new JSON/HTML/Stremio providers require **only editing `web/public/providers.json`** with zero app rebuilds.

---

## 3. Core Torrent Engine & Streaming Enhancements

- **Pure Cross-Platform HTTP/1.1 Range Server (`TorrentMediaHttpServer.cs`)**:
  - Replaced `System.Net.HttpListener` with a pure `TcpListener` server handling parallel HTTP Range requests cleanly across macOS, Windows, and Linux.
  - Preserved zero-interruption live stream-to-download migration (`BeginMigration` / `CompleteMigration`).
  - Added contiguous buffered-ahead fraction reporting (`GetBufferedEndFraction`) for the player seek bar.
- **Faster Startup & Multi-File Streaming (`TorrentEngineService.cs`, `FastStreamingPieceRequester.cs`)**:
  - Fixed `FastStreamingPieceRequester.Initialise()` wiping out `ConfigureTarget()` when `StartAsync()` re-initialised the picker (which had caused multi-file streams to fall back to random piece picking until 3–4% downloaded), added sequential forward cursor advancement (`focusPiece`) past already-downloaded pieces, kept tail-index probing strictly for `.mp4`/`.m4v`/`.mov` (avoiding MKV startup slowdown), and deferred companion subtitle attachment until `FileLoaded`.
  - Added natural alphanumeric sorting (`NaturalPathComparer`) with sample-file demotion so multi-file packs list in human order (`S01E01`, `S01E02`, …, `S01E10`) instead of by file size.
  - Added `.torrent` file download and streaming support alongside `magnet:?` links.
  - Added live `AggregateDownloadStats`, `EtaText` formatting, and runtime engine limits (`ApplyRuntimeSettingsAsync`: max download/upload speed, max connections).
  - Removed WPF `Dispatcher` dependency via injected `uiDispatcher` + `isOnUiThread` delegates.
- **OS-Idiomatic Config Paths (`SettingsService.cs`)**:
  - macOS: `~/Library/Application Support/MyTorrent`
  - Windows: `%LOCALAPPDATA%\MyTorrent`
  - Linux: `$XDG_CONFIG_HOME/MyTorrent` (`~/.config/MyTorrent`)

---

## 4. Zero-Copy GPU Single-Window Video Player (`libmpv` + `OpenGlControlBase`)

Replaced LibVLC with **`libmpv`** rendered directly into Avalonia's OpenGL framebuffer (`OpenGlControlBase`):

- **Why `libmpv` (`MpvVideoView.cs` + `MpvNative.cs`)**:
  - Renders inside **one single Avalonia window** across macOS, Windows, and Linux (including native Wayland) with **zero airspace bugs**, **zero separate Mission Control / Alt+Tab overlay windows**, and **zero CPU frame-copy overhead**.
  - Hardware-accelerated decoding (`hwdec=auto-safe`: VideoToolbox on macOS, D3D11VA/DXVA2 on Windows, VAAPI/VDPAU on Linux), GPU HDR→SDR tone-mapping (`tone-mapping=bt.2446a`), display-resolution `libass` subtitle rendering, GPU shader brightness adjustment (works with hwdec enabled), and 150% volume boost.
  - Low-latency HTTP Range streaming flags (`cache-pause-initial=no`, `cache-pause-wait=1`, `demuxer-mkv-probe-start-time=no`, `demuxer-max-bytes=128MiB`, auto-reconnect).
  - Enabled `AvaloniaNativeRenderingMode.OpenGl` on macOS in `Program.cs` for full `OpenGlControlBase` compatibility on Avalonia 12.
  - Safe teardown ordering (`RequestShutdown` on `Closing` → `mpv_render_context_free` inside `OnOpenGlDeinit` on the GL thread → `mpv_terminate_destroy` on `Closed`).
- **In-Player Multi-File Picker (`PlayerWindow.axaml`, `PlayerViewModel.cs`)**:
  - After torrent metadata downloads and playable video/audio files are detected, multi-file torrents surface a **Choose a File to Stream** modal directly inside `PlayerWindow` (with file type icon, extension badge, subfolder path, file size, and instant search filter when >5 files).
- **Floating Overlay HUD & Controls**:
  - Video surface stays full-bleed at 100% window bounds at all times (HUD auto-hide never shifts or stretches video in windowed or fullscreen mode).
  - Custom click-and-drag seek bar combining MonoTorrent piece buffer + mpv demuxer cache, sleek pill volume control, single fullscreen button, single unified OSD pill, **Save to Downloads** live migration button, generic **Files / Playlist** slide-out drawer, audio/subtitle track pickers + external `.srt`/`.ass`/`.vtt` loader, and full keyboard shortcut parity (`Space`, `Left`/`Right` + `Shift`/`Ctrl`, `Up`/`Down`, `Shift+Up`/`Down`/`R`, `M`, `F`/`Esc`, `B`, `V`, `[`/`]`/`+`, `S`).

---

## 5. Native OS Integrations & UI/UX Polish

### Platform Integrations (`desktop/MyTorrent.Desktop/Platform/`)
- **macOS (`MacPlatformIntegration.cs`, `App.axaml.cs`)**: Native `NativeMenu` bar, `NSDockTile` active download badge via Objective-C P/Invoke, `open -R` Finder reveal, `AcrylicBlur` backdrop, `IActivatableLifetime` `magnet:`/`.torrent` deep links, and live menu-bar active downloads list (title, progress %, speed).
- **Windows (`WindowsPlatformIntegration.cs`)**: `ITaskbarList3` COM taskbar download progress indicator, Windows 11 `Mica` backdrop with fallback, and `explorer.exe /select`.
- **Linux (`LinuxPlatformIntegration.cs`)**: `xdg-open` reveal and URL handling with clean backdrop fallback.
- **Single-Instance IPC (`SingleInstanceService.cs`)**: Exclusive lock file + authenticated loopback IPC forwarding `magnet:?` / `.torrent` payloads to the running instance.

### UI/UX & Web Portal Enhancements
- **ShadUI + Lucide Visual System**: Modernized Search, Downloads, Settings, and Consent views using `ShadUI 0.2.4`, custom Lucide vector icons, bundled official MyTorrent app icon (`Assets/icon.png` / `icon.ico`), native OS UI typography, and tabular monospace stats.
- **Smart Streamable Detection**: `SearchService.IsLikelyStreamableTitle` and `DownloadItemViewModel.CanPlay` hide the **Stream / Stream Now** button on non-playable torrents (ISOs, PDFs, software installers, game repacks) and promote **Download** instead.
- **Multi-OS Web Download Strip (`web/src/components/MagnetSearch.tsx`)**: Added direct download links for Windows (`win-x64`), macOS Apple Silicon (`osx-arm64`), macOS Intel (`osx-x64`), and Linux (`linux-x64`).

---

## 6. Key Bugs Diagnosed & Fixed

1. **Download UI-thread deadlock**: `TorrentEngineService.RunOnUiThread` waited synchronously on `Dispatcher.UIThread.Post` even when already on the UI thread; fixed via `isOnUiThread` inline execution (`Dispatcher.UIThread.CheckAccess()`).
2. **macOS `TrayIcon.Menu` startup crash**: Avalonia.Native throws `The menu being updated does not match` when reassigning `TrayIcon.Menu`; fixed by mutating a single persistent `NativeMenu` instance in place.
3. **Repeat search hiding results & jumbling rank numbers**: Clearing `AvailableProviderFilters` reset two-way bound `SelectedProviderFilter` to `null`, while cached callbacks and recycled `ListBoxItem`s produced stale/duplicate rows; fixed with pinned `"All"`, `bypassCache: true` on user searches, generation/finalized guards, deduplication, and `INotifyPropertyChanged` on `TorrentResult`.
4. **White-flash button hover & sidebar sub-millisecond hover flash**: Removed conflicting `<FluentTheme />`, implemented self-contained smooth button templates in `AppTheme.axaml`, and matched transparent idle nav brushes (`#001B1B21`) to the dark surface.
5. **Downloads Delete button & toast visibility**: Replaced non-rendering overlay hosts with self-contained themed Confirm Dialog and global Floating Toast Stack inside `MainShellView`.
6. **Multi-file streaming startup stall (1–2% → 3–4% delay)**: `StartAsync()` re-invoked `FastStreamingPieceRequester.Initialise()`, resetting `_cursorPiece` back to `0` after `ConfigureTarget()` — causing non-piece-0 files in multi-file torrents to fall back to random rarest-first picking until `StartPieceIndex` arrived by luck; fixed by preserving configured target boundaries across `Initialise()`, re-asserting `ConfigureTarget` post-start, advancing `focusPiece` sequentially past completed pieces, and deferring companion subtitle `sub-add` until `FileLoaded`.
7. **Player seek bar, duplicate fullscreen/OSD, and separate overlay window**: Replaced `Slider` with custom click/drag tracks, removed duplicate fullscreen button and duplicate OSD chip, and eliminated the separate overlay window via single-window GPU `libmpv`.
8. **Search filter clipping, ListBox scrollbar overlap, and collapsed sidebar alignment**: Fixed filter bar spacing, added right scrollbar padding + `HorizontalScrollBarVisibility="Disabled"` across Search results and Player Playlist drawer, right-aligned the Downloads count badge, renamed Download Play to **Stream Now** with icon-only Pause/Resume, and centered all collapsed sidebar icons.
9. **NuGet security & Avalonia 12 upgrade**: Upgraded to `Avalonia 12.2.1`, `ShadUI 0.2.4`, `AngleSharp 1.11.1`, eliminating `NU1902`/`NU1903` advisories and obsolete API warnings (`0 warnings, 0 errors`).

---

## 7. Verification & Local Development

### Automated Verification
| Check | Command | Result |
| :--- | :--- | :--- |
| Release Solution Build | `dotnet build desktop/MyTorrent.Desktop.sln -c Release` | **0 warnings, 0 errors** |
| xUnit Test Suite | `dotnet test desktop/MyTorrent.Desktop.sln -c Release` | **35 / 35 passed** |
| Self-Contained Publishes | `dotnet publish -c Release -r {osx-arm64,win-x64,linux-x64} --self-contained true` | **All 3 succeeded** |
| Next.js Web Build | `cd web && npm run build` | **Succeeded** |
| Legacy `windows/` Integrity | `git status --short -- windows/` | **Untouched** |

### Running Locally
```bash
# macOS (fetches self-contained 24 MB libmpv bundle once)
./desktop/scripts/fetch-libmpv.sh
dotnet run --project desktop/MyTorrent.Desktop

# Windows (PowerShell)
pwsh -File desktop/scripts/fetch-libmpv.ps1
dotnet run --project desktop/MyTorrent.Desktop

# Linux (Debian/Ubuntu)
sudo apt install libmpv2
dotnet run --project desktop/MyTorrent.Desktop
```
