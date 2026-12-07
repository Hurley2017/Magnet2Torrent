# MyTorrent Cross-Platform Avalonia Migration — Session Handoff

> **Status:** Planning complete and approved by the user. Ready to execute **Phase 1 through Phase 5** from a clean `main` branch (`330f1db`, v3.0.0).
> **Companion Plan Artifact:** `file:///Users/sudipghosh/.gemini/antigravity/brain/2a5e60bc-d48e-4f19-b7fd-0ce6ac65ac20/implementation_plan.md`

---

## 1. Confirmed Decisions (Do Not Re-Ask)

1. **Repository Layout**:
   - Build the new cross-platform Avalonia solution in **`desktop/`** while keeping **`windows/`** intact as a reference until parity is verified.
   - Split cleanly into 4 projects so a future `MyTorrent.Android` head can drop in later without refactoring:
     - `desktop/MyTorrent.Core` (`net10.0` class library)
     - `desktop/MyTorrent.UI` (`net10.0` shared Avalonia Views, ViewModels, `ShadUI`, Lucide icons — `UserControl` roots, no desktop-only `Window` APIs inside shared views)
     - `desktop/MyTorrent.Desktop` (`net10.0` thin Windows/macOS/Linux host: `MainWindow`, `PlayerWindow`, `TrayIcon`, `NativeMenu`, `IPlatformIntegration`)
     - `desktop/MyTorrent.Tests` (`net10.0` xUnit test project)
2. **Target Framework**: **`net10.0`** across all projects in `desktop/` (matching the installed `.NET 10.0.403` SDK; self-contained publishes for `osx-arm64`, `osx-x64`, `win-x64`, `linux-x64`).
3. **UI Library & Iconography**:
   - **`ShadUI`** (shadcn/ui-inspired Avalonia component library) + `CommunityToolkit.Mvvm`.
   - **Lucide icons** (`desktop/MyTorrent.UI/Styles/LucideIcons.axaml` using official MIT-licensed Lucide 24×24 stroke vector geometries + a reusable `LucideIcon` control).
   - Native OS sans typography (`SF Pro` / `Segoe UI Variable` / system sans) for chrome/labels; tabular monospace only for speeds, sizes, seeds/peers, and timecodes.
4. **Shared Versioned Scraper Config (`providers.json`) + User-Confirmed OTA Banner**:
   - Single declarative **`web/public/providers.json`** shared by both **`web/`** (`cheerio`) and **`desktop/MyTorrent.Core`** (`AngleSharp` — matching `cheerio`'s standard CSS selectors 1:1).
   - Contains `schemaVersion` (`1`), SemVer `version` (e.g. `"1.0.0"`), optional `releaseNotes`, `defaultTrackers`, `extraPublicTrackers`, `allowedMagnetHosts`, `magnetResolver` selectors, and all 9 `providers[]` (`type: "json"` and `type: "html"`).
   - **Desktop default**: `web/public/providers.json` is embedded at build time into `MyTorrent.Core`. On startup, Desktop loads the higher valid SemVer between the embedded build-time config and any downloaded cache (`AppDataDirectory/providers.cache.json`).
   - **Non-intrusive OTA update flow**: Background `CheckForUpdateAsync()` fetches the remote `providers.json` (HTTPS-only, strict schema/regex/SSRF validation — zero arbitrary code execution). If remote SemVer > active version, do **NOT** silently overwrite — show a dismissible **top banner** across all desktop views: *"New provider updates available (vX.Y.Z) — Download Now"*. Clicking **Download Now** persists to cache, hot-reloads `SearchService` (clearing stale search cache) with no restart, and shows a toast confirmation.
   - Settings includes active version, source (`Built-in` vs `Downloaded`), remote URL, **Check for Updates**, and **Reset to Built-In**.
5. **LibVLC Native Runtime Bundling**:
   - `LibVLCSharp` + `LibVLCSharp.Avalonia` with conditional per-RID native runtime packages in `MyTorrent.Desktop.csproj` (`VideoLAN.LibVLC.Windows` on Windows, `VideoLAN.LibVLC.Mac` on macOS, system/bundled libvlc on Linux).
6. **Web Portal (`web/`)**:
   - Keep `web/` as Next.js 15 on Vercel (Root Directory = `web`).
   - Refactor `web/src/lib/providers.ts` & `catalog.ts` to run off `web/public/providers.json` for 100% parity with Desktop.
   - Update download links in `web/src/components/MagnetSearch.tsx` for Windows, macOS, and Linux releases.
7. **Full Scope**: Execute **all 5 phases** end-to-end and verify builds, tests, and web regression checks.

---

## 2. Environment & Codebase Audit Findings

### Local Machine Environment
- **OS**: macOS (Apple Silicon `arm64`)
- **`.NET SDK`**: `10.0.403` (`/usr/local/share/dotnet/sdk`)
- **Node.js**: `v24.21.0` (`web/node_modules` already installed)
- **Git**: `main` at `330f1db` (Release v3.0.0)

### Key Existing Files (Reference)
- **Windows Services & Models** (all in `windows/MyTorrent/`):
  - `Services/SearchService.cs` (1,312 lines) — 9 providers (`ThePirateBay`, `Knaben`, `TorrentsCSV`, `LimeTorrents`, `InternetArchive`, `Nyaa`, `SubsPlease`, `1337x`, `EZTV`), mirror fallbacks, Cinemeta/TVMaze media dossier matching, speed-tier heuristics, SSRF-allowlisted magnet resolver.
  - `Services/TorrentEngineService.cs` (1,236 lines) — `MonoTorrent 3.0.2` engine, DHT/PEX/LPD, 256 MB disk cache, `downloads.json` persistence, temporary streaming sessions, live stream-to-download migration (`BeginMigration`/`CompleteMigration`).
  - `Services/FastStreamingPieceRequester.cs` (332 lines) — custom `IStreamingPieceRequester` prioritizing first playback piece + MP4 `moov` tail probe + sliding lookahead window.
  - `Services/TorrentMediaHttpServer.cs` (502 lines) — local loopback HTTP range server backed by MonoTorrent `DiskManager` + piece bitfield.
  - `Services/SettingsService.cs` (90 lines) — JSON settings + legacy `Magnet2Torrent` migration.
  - `Models/TorrentModels.cs` (257 lines) — `TorrentResult`, `MediaMetadata`, `ProviderStat`, `SearchResponse`, `SearchNavigationHistory`, `MediaFileOption`, `DownloadItemViewModel`, `AppSettings`.
  - `Services/SystemTrayService.cs` (112 lines) — WinForms `NotifyIcon` (Windows-only; replaced by Avalonia `TrayIcon` + platform adapters).
  - `Controls/BuiltInPlayerControl.xaml.cs` (905 lines) & `Views/PlayerWindow.xaml.cs` (182 lines) — dedicated LibVLCSharp player with VLC shortcuts (`Space`, arrows, `Shift`/`Ctrl` seek, `Up`/`Down` volume, `M`, `Shift+Up/Down/R` brightness, `B` audio, `V` subs, `[`/`]`/`=` speed, `F`/`F11` fullscreen, `S` close).
  - `MyTorrent.Tests/CoreServicesTests.cs` (941 lines, **20 xUnit tests**) — already pure core tests!
- **Web Portal** (`web/`):
  - `src/lib/providers.ts`, `src/lib/media.ts`, `src/lib/catalog.ts`, `src/app/api/search/route.ts`, `src/app/api/magnet/route.ts`, `src/app/api/providers/route.ts`, `src/components/MagnetSearch.tsx`, `vercel.json`.

### Critical Audit Gotchas Already Identified
1. **Zero WPF imports in Core except 1 line**: `windows/MyTorrent/Services/TorrentEngineService.cs:387` calls `App.Current?.Dispatcher` inside `PostOnUiThread`. Replace with an injected `Action<Action>? uiDispatcher = null`.
2. **Replace `HttpListener` in `TorrentMediaHttpServer`**: `System.Net.HttpListener` has macOS/Linux concurrency/cancellation quirks on aborted Range probes. Replace with a lightweight `TcpListener` HTTP/1.1 Range server (or embedded Kestrel) preserving exact `Register`/`BeginMigration`/`CompleteMigration`/`TryParseRange` semantics.
3. **Bug to fix — invisible alerts on Downloads tab**: In WPF `MainWindow.xaml:149`, `AlertBanner` lived inside `SearchWorkspacePanel`, hiding Downloads errors. Use a global root toast overlay (`ShadUI` `ToastManager`).
4. **Bug to fix — search cancellation & unbounded cache**: Pass `CancellationToken` into search calls and bound the search cache with TTL/max-entries.
5. **UX fixes**:
   - Replace hardcoded `Consolas` font everywhere.
   - Replace dynamic window-height pagination with virtualized smooth-scrolling feed + Sort/Filter pills.
   - Replace blocking `MessageBox.Show(YesNoCancel)` dialogs (`MainWindow.xaml.cs:923,954`) with themed `ShadUI` explicit-action dialogs (`Stream Now`, `Download`, `Remove & Delete Files`, `Keep Files`).
   - Add progressive per-provider search streaming instead of waiting up to 6s on the slowest source.
   - Expose existing live migration as a **"Save to Downloads"** button inside `PlayerWindow`.
   - Remove Win32 `user32.dll` `GetCursorPos` polling in player; plan airspace-safe HUD for `LibVLCSharp.Avalonia` `VideoView` across macOS/Windows/Linux.
   - Handle macOS `magnet:` / `.torrent` open events via Avalonia `IActivatableLifetime.Activated` (macOS does not pass URL schemes via CLI `args[]`).
   - Replace Windows-only `Local\` `Mutex` + `NamedPipeServerStream` with a crash-safe cross-platform single-instance lock + IPC forwarder.

---

## 3. Execution Phases

### Phase 1 — Shared `providers.json` & Cross-Platform `MyTorrent.Core` + `MyTorrent.Tests`
- Create `web/public/providers.json` (`schemaVersion: 1`, `version: "1.0.0"`, all 9 providers, trackers, magnet resolver, allowlist).
- Create `desktop/MyTorrent.Desktop.sln`, `desktop/MyTorrent.Core`, and `desktop/MyTorrent.Tests` (`net10.0`).
- Implement `ProviderConfigManager` (embedded default, cache version precedence, `CheckForUpdateAsync`, `DownloadAndApplyUpdateAsync`, `ResetToBuiltIn`, strict HTTPS/schema/regex validation).
- Implement generic JSON + `AngleSharp` CSS-selector `SearchService` with progressive provider callbacks + bounded TTL cache + cancellation.
- Port `TorrentEngineService` (injected UI dispatcher, `.torrent` file support, `AggregateDownloadStats`, `EtaText`, runtime bandwidth/connection limits, `SaveActiveStreamToDownloadsAsync`), `FastStreamingPieceRequester`, `SettingsService` (OS-idiomatic paths + expanded `AppSettings`), and `TorrentMediaHttpServer` (cross-platform `TcpListener` HTTP/1.1 Range server + buffered range reporting).
- Refactor `web/src/lib/providers.ts` & `catalog.ts` to execute from `web/public/providers.json`.
- Port all 20 xUnit tests + add tests for `ProviderConfigManager`, version comparison/OTA rejection, generic JSON/HTML scraping, progressive search, `.torrent` support, and cross-platform HTTP range streaming.
- **Gate:** `dotnet test desktop/MyTorrent.Desktop.sln -c Release` and `cd web && npm run build` both pass.

### Phase 2 — Native OS Integration Layer (`desktop/MyTorrent.Desktop/Platform/`)
- Implement `IPlatformIntegration` + `MacPlatformIntegration` (global `NativeMenu`, `TrayIcon` status item, `NSDockTile` badge, `open -R` Reveal in Finder, `AcrylicBlur` vibrancy, `IActivatableLifetime` `magnet:`/`.torrent` open events), `WindowsPlatformIntegration` (`TrayIcon`, `ITaskbarList3` taskbar download progress bar, `Mica` backdrop, `explorer /select,`), `LinuxPlatformIntegration` (StatusNotifier `TrayIcon`, `xdg-open`), and cross-platform `SingleInstanceService`.

### Phase 3 — Redesigned `ShadUI` + Lucide UI (`desktop/MyTorrent.UI` & `desktop/MyTorrent.Desktop`)
- Add `Styles/LucideIcons.axaml` + `LucideIcon` control and `ShadUI` theme setup (`System`/`Dark`/`Light`).
- Build split-view shell (`MainWindow` + `MainShellView` in `MyTorrent.UI`) with extended titlebar, collapsible left rail (Search, Downloads with live count/speed, Settings, active Now Playing pill), **top Provider Update Banner**, global `ShadUI` Toast overlay, and themed explicit-action modal dialogs.
- Build `SearchView` (Home quick-actions + recent searches, progressive results, collapsible Source Status bar, virtualized smooth list + Sort/Filter pills, async cached Media Dossier poster), `DownloadsView` (drag-and-drop `.torrent`/`magnet:`, aggregate transfer bar, ETA, Play/Pause/Reveal/Remove), `SettingsView` (folder, speed caps, connections, HW accel, audio/sub prefs, tray behavior, theme, Provider Config Updates with Check/Reset, legal consent), and first-run consent view.

### Phase 4 — Dedicated Cross-Platform Video Player (`PlayerWindow` + `LibVLCSharp.Avalonia`)
- Build independent `PlayerWindow` + `PlayerViewModel` with `LibVLCSharp.Avalonia` `VideoView`, hardware decoding toggle, airspace-safe auto-hiding HUD + OSD/buffering overlay, timeline scrubber with buffered-ahead bar, Lucide media icons, playback speed badge, audio/sub track pickers + external sub loader, slide-out Playlist/Episode drawer, **"Save to Downloads"** live migration button, and full VLC keyboard shortcut parity.

### Phase 5 — Cross-Platform Packaging, CI/CD & Web Download Links
- Add `desktop/packaging/windows/MyTorrent.iss`, `desktop/packaging/macos/Info.plist` (`magnet:` + `.torrent`), `desktop/packaging/linux/mytorrent.desktop`.
- Add `.github/workflows/release.yml` building self-contained `win-x64` (Inno Setup `.exe`), `osx-arm64`/`osx-x64` (`.app`/`.dmg`), and `linux-x64` (`.AppImage`/`.tar.gz`).
- Update `web/src/components/MagnetSearch.tsx` with Windows, macOS, and Linux download links.

---

## 4. Verification Commands

```bash
# 1. Run full cross-platform test suite
dotnet test desktop/MyTorrent.Desktop.sln -c Release

# 2. Build solution & verify cross-RID self-contained publishes
dotnet build desktop/MyTorrent.Desktop.sln -c Release
dotnet publish desktop/MyTorrent.Desktop/MyTorrent.Desktop.csproj -c Release -r osx-arm64 --self-contained true
dotnet publish desktop/MyTorrent.Desktop/MyTorrent.Desktop.csproj -c Release -r win-x64 --self-contained true
dotnet publish desktop/MyTorrent.Desktop/MyTorrent.Desktop.csproj -c Release -r linux-x64 --self-contained true

# 3. Verify Vercel Next.js web portal still builds cleanly
cd web && npm run build

# 4. Launch app locally on macOS for manual UI/player/tray verification
dotnet run --project desktop/MyTorrent.Desktop
```
