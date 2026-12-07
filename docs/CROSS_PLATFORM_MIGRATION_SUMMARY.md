# MyTorrent v4.0.0 — Cross-Platform Desktop Migration Summary

**Baseline:** `main` (`v3.0.0`, commit `330f1db` — Windows-only WPF client + Next.js web portal)  
**Target Version:** `v4.0.0` (`feat/cross-platform-avalonia-desktop`)  
**Target Runtime:** `.NET 10` (`net10.0`), `Avalonia 12.2.1`, `ShadUI 0.2.4`, `libmpv`, `MonoTorrent 3.0.2`, `AngleSharp 1.11.1`, `Next.js 15.5`

> Legacy `windows/` (WPF `v3.0.0`) is kept completely untouched on `main` as a safe fallback while the new cross-platform desktop app lives cleanly under `desktop/`.

---

## 1. Cross-Platform Desktop Support (macOS, Windows & Linux)

`v3.0.0` was Windows-only (WPF + `LibVLCSharp.WPF` + `System.Net.HttpListener`). This release introduces a clean, modular cross-platform desktop application under `desktop/`:

- **`desktop/MyTorrent.Core`** (`net10.0`): Headless, UI-framework-independent torrent engine, search service, OTA provider config manager, HTTP/1.1 Range server, and settings persistence.
- **`desktop/MyTorrent.UI`** (`net10.0`): Shared Avalonia 12 + `ShadUI` views, ViewModels, Lucide 24×24 vector icon system, dark/light/system theme support, and platform host abstraction (`IAppPlatformHost`).
- **`desktop/MyTorrent.Desktop`** (`net10.0`): Thin OS host implementing native macOS, Windows, and Linux integrations plus the dedicated `PlayerWindow`.
- **`desktop/MyTorrent.Tests`** (`net10.0`, xUnit): 57 automated tests covering core search, OTA updates, SSRF/URL guards, Range buffering, single-instance IPC, `libmpv`, in-player file picking, Downloads inspector tabs, and streaming piece scheduling.

### Native OS Integrations
- **macOS (`osx-arm64`, `osx-x64`)**: Native `NativeMenu` menu bar, `NSDockTile` active download badge (Objective-C P/Invoke), Finder file reveal (`open -R`), `AcrylicBlur` backdrop, `IActivatableLifetime` `magnet:?` / `.torrent` deep links, live menu-bar active downloads list (title, progress %, speed), and `~/Library/Application Support/MyTorrent` config storage.
- **Windows (`win-x64`)**: `ITaskbarList3` COM taskbar download progress bar (normal/paused/error states), Windows 11 `Mica` backdrop with fallback, `explorer.exe /select` reveal, and `%LOCALAPPDATA%\MyTorrent` config storage.
- **Linux (`linux-x64`)**: `xdg-open` reveal and URL handling, `.desktop` MIME handler (`x-scheme-handler/magnet`, `application/x-bittorrent`), AppImage + `.tar.gz` bundles, and `$XDG_CONFIG_HOME/MyTorrent` config storage.
- **Cross-Platform Single-Instance IPC**: Exclusive OS lock file + authenticated loopback IPC forwarding incoming `magnet:?` URIs and `.torrent` file paths to the primary running instance.

---

## 2. Unified Declarative `providers.json` (`v1.1.0`) & User-Confirmed OTA Updates

In `v3.0.0`, provider scrapers and tracker lists were hardcoded separately in C# (`windows/`) and TypeScript (`web/`), requiring a full app rebuild whenever a site mirror, CSS selector, or tracker changed.

- **Single Source of Truth (`web/public/providers.json`)**:
  - Embedded into `MyTorrent.Core` at build time and served live from `https://magnet2torrent-iota.vercel.app/providers.json` (with GitHub raw fallback).
  - Executed identically by `AngleSharp` in `MyTorrent.Core` and `cheerio` in `web/src/lib/providers.ts`.
  - Supports three declarative provider types:
    - **`json`**: Flat arrays (`ThePirateBay`, `Knaben`, `TorrentsCSV`, `InternetArchive`), nested `expandArray` (`YTS`), and `objectMap` (`SubsPlease`).
    - **`html`**: Mirror-aware CSS selector scrapers (`LimeTorrents`, `Nyaa`, `1337x`, `EZTV`).
    - **`stremio`**: IMDb-keyed multi-tracker stream aggregators (`Torrentio` via `movieUrlTemplate` / `seriesUrlTemplate`).
- **New Tracker APIs & Refreshed Public Trackers**:
  - Added **`YTS`** (`movies-api.accel.li`) for 720p/1080p/2160p HD movie torrents.
  - Added **`Torrentio`** (`torrentio.strem.fun`) aggregating 4K HDR / BluRay torrents across 1337x, YTS, RARBG, Nyaa, Rutracker, TPB, and more using Cinemeta IMDb IDs — surfacing high-seed streams even when individual torrent domains are ISP-blocked.
  - Expanded and refreshed `defaultTrackers` + `extraPublicTrackers` with 20+ live high-uptime UDP/HTTP/HTTPS public trackers.
- **Non-Intrusive, User-Confirmed OTA Updates (`ProviderConfigManager`)**:
  - Silently checks for a higher SemVer remote catalog on startup without ever auto-overwriting local config.
  - Displays a dismissible top banner (*"New provider updates available — Download Now"*); user confirmation validates HTTPS, rejects private/loopback SSRF hosts, validates schema & regexes, writes atomically to `providers.cache.json`, clears the search cache, and hot-reloads immediately with zero restart.
  - Settings exposes **Check for Updates** and **Reset to Built-In**.
  - Future mirror changes, selector updates, tracker refreshes, and new JSON/HTML/Stremio providers require **editing only `web/public/providers.json`** with no desktop rebuild.

---

## 3. Zero-Copy GPU Video Player (`libmpv` + `OpenGlControlBase`)

Upgraded from `v3.0.0`'s Windows-only WPF `LibVLCSharp` host (which suffered from native child-window airspace limitations) to a **single-window, zero-copy GPU-composited `libmpv` player**:

- **Hardware-Accelerated Single-Window Rendering (`MpvVideoView.cs`, `MpvNative.cs`)**:
  - Renders directly into Avalonia's OpenGL framebuffer (`OpenGlControlBase`) inside one window across macOS, Windows, and Linux (including native Wayland) with zero airspace bugs and zero CPU frame copies.
  - Enables `hwdec=auto-safe` (VideoToolbox / D3D11VA / VAAPI), `bt.2446a` GPU HDR→SDR tone-mapping, display-resolution `libass` subtitle rendering, GPU shader brightness control (works with hardware decoding enabled), 150% volume boost, and low-latency HTTP Range streaming (`cache-pause-initial=no`, `demuxer-max-bytes=128MiB`, auto-reconnect).
- **In-Player Multi-File Picker**:
  - When streaming a multi-file torrent, metadata is inspected and all playable video/audio files are surfaced directly inside `PlayerWindow` with file type icons, extension badges (`MKV`, `MP4`, `FLAC`, etc.), subfolder paths, file sizes, and an instant filter box for large packs (>5 files).
- **Modern Floating Overlay HUD**:
  - Full-bleed video canvas with floating Top HUD, Bottom Control Deck, single unified OSD pill, and slide-out **Files / Playlist** drawer — HUD auto-hide never shifts or stretches the video in windowed or fullscreen mode.
  - Custom click-and-drag seek bar with combined MonoTorrent piece-buffer + mpv demuxer-cache buffered-ahead indicator, sleek pill volume control, **Save to Downloads** zero-interruption live stream migration, audio/subtitle track pickers + external `.srt`/`.ass`/`.vtt` loader, and full keyboard shortcut parity (`Space`, `Left`/`Right` + `Shift`/`Ctrl`, `Up`/`Down`, `Shift+Up`/`Down`/`R`, `M`, `F`/`Esc`, `B`, `V`, `[`/`]`/`+`, `S`).

---

## 4. Core Engine, Downloads & Search Enhancements Over `v3.0.0`

- **Pure `TcpListener` HTTP/1.1 Range Server (`TorrentMediaHttpServer`)**: Replaced `System.Net.HttpListener` with a cross-platform `TcpListener` implementation supporting parallel Range probes, live stream-to-download migration, and contiguous buffered-ahead calculation (`GetBufferedEndFraction`).
- **`.torrent` File Support**: Added full `.torrent` file streaming and downloading (via file picker, drag-and-drop, and OS file associations) alongside `magnet:?` links.
- **Downloads Manager Improvements**:
  - Added per-download **ETA** (`EtaText`), live aggregate download/upload speeds & active counts across the sidebar, Dock/Taskbar, and system tray menu, and runtime bandwidth/connection limits (`MaxDownloadRateKBps`, `MaxUploadRateKBps`, `MaxConnections`) applied live without restart.
  - Clear **Stream Now** action shown only when torrent metadata confirms playable media (hidden on ISOs, PDFs, software installers), icon-based Pause/Resume toggle, and explicit-action Delete confirmation (*"Remove & Delete Files"* vs *"Keep Files"*).
- **Smart Search & Media Dossiers**:
  - Progressive multi-source search with collapsible Source Status panel, Cinemeta + TVMaze Movie/Series Dossier cards with cached posters, Sort & Filter pills (`Exact Matches`, `4K / 1080p`, provider filter), and smart streamability detection hiding the Stream button on non-video torrents (e.g., Linux ISOs, ebooks, installers) in favor of Download.
- **Global Notification System**: Root-level themed Confirm Dialog and Floating Toast Stack visible across Search, Downloads, and Settings tabs.
- **Web Portal Multi-OS Download Links (`web/src/components/MagnetSearch.tsx`)**: Added direct download links for Windows (`win-x64`), macOS Apple Silicon (`osx-arm64`), macOS Intel (`osx-x64`), and Linux (`linux-x64`).

---

## 5. `v3.0.0` Baseline Issues Fixed

1. **Multi-file torrent streaming stall (`FastStreamingPieceRequester`)**: In `v3.0.0`, `StartStreamAsync` called `ConfigureTarget(targetFile)` before `StartAsync()`, and MonoTorrent's `StartAsync()` invoked `FastStreamingPieceRequester.Initialise()` which reset `_cursorPiece = 0` and `_fileStartPiece = 0`. For any multi-file torrent where the chosen file started after piece `0`, the picker fell back to random rarest-first picking until `StartPieceIndex` arrived by luck (delaying playback until 3–4% downloaded). Fixed by preserving configured target bounds across `Initialise()`, re-asserting `ConfigureTarget` post-start, and advancing `focusPiece` strictly sequentially past completed pieces.
2. **Multi-file playlist ordering**: `v3.0.0` ordered multi-file torrent entries by file size descending (e.g., `S01E01`, `S01E08`, `S01E07`, `S01E03`). Replaced with `NaturalPathComparer` (demoting `sample` files) so multi-file packs always sort cleanly in natural alphanumeric order (`S01E01`, `S01E02`, `S01E03`, …, `S01E10`).
3. **Companion subtitle contention on multi-file startup**: Filtered companion `.srt`/`.ass`/`.vtt` subtitles to those matching the selected file (or already downloaded) and deferred `sub-add` until after `FileLoaded` so undownloaded subtitles from other files never contend with initial video startup.
4. **Stream button shown on non-media search results**: Added title/extension heuristics (`IsLikelyStreamableTitle`) and metadata checks (`CanPlay`) so non-media torrents display Download as the primary action instead of a dead-end Stream button.

---

## 6. Packaging, CI/CD & Verification

- **Native `libmpv` Bundling**: Added `desktop/scripts/fetch-libmpv.sh` (macOS self-contained 24 MB `media-kit/libmpv-darwin-build` bundle with `@loader_path` + ad-hoc signing) and `desktop/scripts/fetch-libmpv.ps1` (Windows `shinchiro/mpv-winbuild-cmake` `libmpv-2.dll`), gitignored under `desktop/MyTorrent.Desktop/native/` and copied per-RID at build/publish time.
- **Release Workflow (`.github/workflows/release.yml`)**: Automated matrix CI running the full xUnit suite on Ubuntu, macOS, and Windows, then packaging and publishing Windows `.exe` (Inno Setup), macOS `.dmg` (`osx-arm64` & `osx-x64`), and Linux `.AppImage` + `.tar.gz`.

### Verification Summary
| Check | Command | Result |
| :--- | :--- | :--- |
| Solution Build | `dotnet build desktop/MyTorrent.Desktop.sln -c Release` | **0 warnings, 0 errors** |
| Test Suite | `dotnet test desktop/MyTorrent.Desktop.sln -c Release` | **57 / 57 passed** |
| Cross-OS Self-Contained Publishes | `dotnet publish -c Release -r {osx-arm64,win-x64,linux-x64} --self-contained true` | **All 3 succeeded** |
| Web Portal Build | `cd web && npm run build` | **Succeeded** |
| Legacy `windows/` Preservation | `git status --short -- windows/` | **Untouched** |

### Local Quick Start
```bash
# macOS
./desktop/scripts/fetch-libmpv.sh
dotnet run --project desktop/MyTorrent.Desktop

# Windows (PowerShell)
pwsh -File desktop/scripts/fetch-libmpv.ps1
dotnet run --project desktop/MyTorrent.Desktop

# Linux (Debian/Ubuntu)
sudo apt install libmpv2
dotnet run --project desktop/MyTorrent.Desktop
```
