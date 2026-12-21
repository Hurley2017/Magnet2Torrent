# 🧲 MyTorrent (Cross-Platform Desktop & Web)

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![Platform](https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux%20%7C%20Web-red.svg)]()
[![GitHub Release](https://img.shields.io/github/v/release/Hurley2017/Magnet2Torrent)](https://github.com/Hurley2017/Magnet2Torrent/releases)

A fast, lightweight **cross-platform desktop BitTorrent search, zero-copy GPU video streamer, and download client** (`desktop/`) for **macOS, Windows, and Linux**, paired with a Next.js **Web search portal** (`web/`) powered by a shared, OTA-updatable `providers.json` catalog.

> [!TIP]
> ### ✨ What's New in v4.3.0
> - **Dark Cinema UI Revamp** *(by [@imsudip](https://github.com/imsudip), PR [#3](https://github.com/Hurley2017/Magnet2Torrent/pull/3))*: Unified dark-only cinema design system across the shell, Library, Search, Downloads, Settings, and Player HUD with centralized tokens, dark tooltips, and crisp `4px` progress bars.
> - **Layered Poster Frames, Hover Lift & Title Marquee**: Fixed rounded-corner border and `BoxShadow` clipping across poster, spotlight, modal, and toast frames; added smooth hover lift with ambient crimson glow and hover-triggered `MarqueeTextBlock` scrolling on 2:3 Library & Continue Watching cards.
> - **Polished Player HUD**: Added `180ms` HUD fade transitions, uniform `34px` glass pill/capsule control grouping (transport, `Prev | Next`, volume, speed, audio/subtitle tracks + `+ Sub`), click-to-toggle remaining time (`-MM:SS` / total duration), and themed overlay modals — preserving `hwdec` smoothness and zero `LayoutUpdated` thrashing.

---

> [!WARNING]
> ### ⚠️ Anti-Piracy & Legal Advisory
> **MyTorrent is developed strictly for legal, legitimate, and educational file distribution.**
> - The BitTorrent protocol is an open peer-to-peer networking protocol widely used for sharing open-source operating systems (e.g., Linux distributions), public-domain archives, Creative Commons media, and large open datasets.
> - **DO NOT USE THIS SOFTWARE FOR COPYRIGHT INFRINGEMENT OR PIRACY.**
> - The authors and contributors do not host, index, or distribute copyrighted content, and do not condone unauthorized copying or piracy of protected works.
> - Users are solely responsible for ensuring that they have the legal right or license to download or stream any content accessed through this software.
>
> For full details, please review the [Legal Disclaimer](DISCLAIMER.md).

---

## 🖥️ Desktop Application (`desktop/`)

Built with **.NET 10**, **Avalonia 12 + ShadUI**, **MonoTorrent**, and GPU-composited **`libmpv`** (`desktop/MyTorrent.Desktop.sln`), shipping self-contained builds for **macOS (Apple Silicon & Intel)**, **Windows x64**, and **Linux x64**:

- **IMDb-Backed Library & Watchlist Ecosystem**:
  - Dedicated **Library** view featuring a spotlight hero banner, **Movies / Series** toggle, dynamic-loading vertical poster grid, and procedurally generated fallback covers when remote artwork is unavailable.
  - Personalized recommendations seeded from your search history, **Continue Watching** with saved resume timestamps and progress bars, **Watchlist** toggling, and automatic series episode progression.
  - Title detail modal surfaces eligible torrents sorted by highest seeder count across all qualities, resolutions, and sizes with one-click **Stream** and **Download** buttons.
- **Multi-Source Progressive Search & Media Dossiers**:
  - Searches across **11 public sources & tracker APIs** (`ThePirateBay`, `Knaben`, `TorrentsCSV`, `YTS`, `Torrentio`, `LimeTorrents`, `InternetArchive`, `Nyaa`, `SubsPlease`, `1337x`, `EZTV`) driven declaratively by `web/public/providers.json`.
  - Automatic **Movie & Series Dossiers** (via Cinemeta + TVMaze) with poster artwork, IMDb rating, runtime, cast, genres, expandable synopsis, Exact-Match partitioning, Sort & Filter pills (`Exact Matches`, `4K / 1080p`, provider filter, inline keyword filter), clickable source status chips, smart streamability detection, and a 3-tier download speed estimate.
  - **User-Confirmed OTA Provider Updates**: Non-intrusive background check surfaces a dismissible top banner whenever a newer `providers.json` is available — hot-reloading new mirrors, selectors, APIs, and public trackers with zero app restart.
- **Zero-Copy GPU Video Player (`libmpv` + `OpenGlControlBase`)**:
  - Single-window hardware-accelerated playback (`VideoToolbox` / `D3D11VA` / `VAAPI`) with `bt.2446a` HDR→SDR tone-mapping, display-resolution `libass` subtitles, GPU brightness control, two-stage buffered seek bar, debounced mid-playback loader, hover seek-time preview, cursor auto-hide, and floating overlay HUD (works seamlessly on macOS, Windows, and Linux Wayland with zero airspace issues).
  - **In-Player Multi-File Picker & Playlist Drawer**: Multi-file torrents automatically surface all playable files inside the player in natural order (`S01E01`, `S01E02`, …) with extension badges, sizes, active-episode highlighting, and instant filtering.
  - **Zero-Interruption Live Save**: Click **Save to Downloads** mid-stream to promote a temporary stream into your permanent Downloads folder without pausing playback.
  - Full keyboard shortcut parity (press `H` or `?` in-player for the cheatsheet): Play / Pause (`Space`), Seek (`Left`/`Right` 10s, `Shift` 3s, `Ctrl` 60s), Volume `0–150%` (`Up`/`Down`), Mute (`M`), Brightness (`Shift+Up`/`Down`, reset `Shift+R`), Audio (`B`), Subtitles (`V`, `+Sub` `.srt`/`.ass`/`.vtt`), Speed (`[`/`]`/`+`), Fullscreen (`F`/`Esc`), Help (`H`/`?`), and Close (`S`).
- **Full-Featured Download Manager & Native OS Integrations**:
  - Supports `magnet:?` links, `.torrent` files, global window drag-and-drop, and OS protocol/file associations via single-instance IPC.
  - Status filters (`All`, `Active`, `Completed`, `Paused`), **Clear Completed**, expandable **Files** (with selective checkboxes that dynamically shrink total download size, progress, and ETA), **Peer Map** (live seeders/leechers/rates), and **Trackers** (live status + re-announce), **Stream Now** for playable downloads, and explicit delete confirmation (*Remove & Delete Files* vs *Keep Files*).
  - Native macOS menu bar active downloads + Dock badge + Finder reveal, Windows Taskbar progress (`ITaskbarList3`) + Mica backdrop, and Linux `xdg-open` + AppImage support.

### Download & Install

Download the installer or package for your OS from [GitHub Releases](https://github.com/Hurley2017/Magnet2Torrent/releases) (or use the versionless `releases/latest/download/` links on the web portal):
- **macOS (Apple Silicon)**: `MyTorrent-4.3.0-osx-arm64.dmg` (`MyTorrent-osx-arm64.dmg`)
- **macOS (Intel)**: `MyTorrent-4.3.0-osx-x64.dmg` (`MyTorrent-osx-x64.dmg`)
- **Windows (x64)**: `MyTorrent-Setup-4.3.0-win-x64.exe` (`MyTorrent-Setup-win-x64.exe`)
- **Linux (x64)**: `MyTorrent-4.3.0-linux-x64.AppImage`, `MyTorrent-4.3.0-linux-x64.deb`, `MyTorrent-4.3.0-linux-x64.snap`, or `MyTorrent-4.3.0-linux-x64.tar.gz`

**Install by Environment:**
- **Windows — PowerShell (`irm | iex`):**
  ```powershell
  irm https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.ps1 | iex
  ```
- **Windows — Scoop (`bucket/mytorrent.json`):**
  ```powershell
  scoop bucket add mytorrent https://github.com/Hurley2017/Magnet2Torrent && scoop install mytorrent
  ```
- **macOS — Homebrew Cask (`brew`):**
  ```bash
  brew tap hurley2017/mytorrent https://github.com/Hurley2017/Magnet2Torrent.git && brew install --cask hurley2017/mytorrent/mytorrent
  ```
- **macOS & Linux — Universal Shell (`curl | bash`):**
  ```bash
  curl -fsSL https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.sh | bash
  ```
- **Linux — Snap (`snap`):**
  ```bash
  sudo snap install mytorrent
  ```
  *(Or install the release package directly: `curl -fsSL https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.snap -o /tmp/mytorrent.snap && sudo snap install /tmp/mytorrent.snap --dangerous`.)*
- **Linux — Debian / Ubuntu (`apt` / `.deb`):**
  ```bash
  curl -fsSL https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.deb -o /tmp/mytorrent.deb && sudo apt install -y /tmp/mytorrent.deb
  ```

### Build & Run from Source

```bash
# 1. Stage native libmpv runtime (once per OS; SHA-256 verified)
./desktop/scripts/fetch-libmpv.sh          # macOS (osx-arm64 / osx-x64)
# pwsh -File desktop/scripts/fetch-libmpv.ps1   # Windows (win-x64)
# sudo apt install libmpv2 patchelf && ./desktop/scripts/fetch-libmpv.sh linux-x64  # Linux (x64)

# 2. Run xUnit tests & launch locally
dotnet test desktop/MyTorrent.Desktop.sln -c Release
dotnet run --project desktop/MyTorrent.Desktop
```

To publish self-contained binaries for any target OS:

```bash
dotnet publish desktop/MyTorrent.Desktop/MyTorrent.Desktop.csproj -c Release -r osx-arm64 --self-contained true
dotnet publish desktop/MyTorrent.Desktop/MyTorrent.Desktop.csproj -c Release -r win-x64 --self-contained true
dotnet publish desktop/MyTorrent.Desktop/MyTorrent.Desktop.csproj -c Release -r linux-x64 --self-contained true
```

### Repository Structure

- `desktop/` — Cross-platform desktop app (`MyTorrent.Core`, `MyTorrent.UI`, `MyTorrent.Desktop`, `MyTorrent.Tests`), packaging assets, and `libmpv` setup scripts.
- `web/` — Next.js web search portal and shared declarative `web/public/providers.json` catalog.
- `windows/` — Legacy Windows WPF client (archived).

---

## 🌐 Web Application (`web/`)

The Web portal ([magnet2torrent-iota.vercel.app](https://magnet2torrent-iota.vercel.app/)) provides browser search via Next.js App Router serverless routes ready for **Vercel**, hosts the shared `providers.json` catalog (`/providers.json`), and offers OS-detected downloads for macOS, Windows, and Linux:

- **Concurrent Provider Search** (`/api/search`) powered by `web/public/providers.json` (including `YTS` and IMDb-backed `Torrentio`) with clickable Source Ledger & speed tier badges
- **Desktop-Parity Filtering & Sorting**: Sort by Best Match, Seeds, Size, Newest, or Speed; filter by Exact Match, 4K/1080p, provider, or inline keyword
- **Automatic Movie & Series Dossiers**: Fetches poster artwork, IMDb rating, runtime, genres, cast, and expandable synopsis
- **On-Demand Magnet Resolution** (`/api/magnet`) with SSRF allowlist protection
- **OS-Aware Desktop Downloads** in header + native modal for all platforms & PowerShell / Homebrew / Snap CLI installers

```bash
cd web
npm install
npm run dev
```

*(When connecting this repository in the Vercel dashboard, set **Root Directory** to `web`.)*

---

## 🤝 Contributors

Special thanks to **[Sudip Ghosh (@imsudip)](https://github.com/imsudip)** for engineering the `v4.0.0` cross-platform Avalonia 12 migration, zero-copy `libmpv` GPU player, declarative `providers.json` OTA system, Downloads inspector, CI/security hardening, and the `v4.3.0` dark cinema UI revamp (PR [#3](https://github.com/Hurley2017/Magnet2Torrent/pull/3)).

---

## ⚖️ License

Distributed under the **MIT License**. See [LICENSE](LICENSE) for more information.
