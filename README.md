# 🧲 MyTorrent (Windows Native App & Web)

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64%20%7C%20Web-red.svg)]()
[![GitHub Release](https://img.shields.io/github/v/release/Hurley2017/Magnet2Torrent)](https://github.com/Hurley2017/Magnet2Torrent/releases)

A lightweight **Windows-native desktop BitTorrent search, dedicated stream player, and download client** (`windows/`), paired with a Next.js **Web search portal** (`web/`).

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

## 🖥️ Windows Native Application (`windows/`)

Built with **.NET 8 WPF**, **MonoTorrent**, and embedded **LibVLCSharp** (`windows/MyTorrent`), packaged as a self-contained Windows installer (`MyTorrent-Setup-2.0.0.exe`) with zero external runtime or VLC install needed:

- **Search Torrents**: Concurrent aggregation across 9 public sources (`ThePirateBay`, `Knaben`, `TorrentsCSV`, `LimeTorrents`, `InternetArchive`, `Nyaa`, `SubsPlease`, `1337x`, `EZTV`) with automatic Movie/Series IMDb dossier, Matched-first sorting, source telemetry ledger, seed/peer pills, and a 3-tier download speed estimate (`Speed: Fast` / `Moderate` / `Slow`) calculated from trackers and seeders.
- **Dedicated Video Player Window**: Spawns an independent `MyTorrent Player` window that keeps playing even if the main window is minimized/closed to the system tray (closing the main window exits completely when no video is playing). Supports full VLC-style keyboard controls:
  - Play / Pause (`Space`), Seek Timeline (`Left`/`Right` 10s, `Shift+Left`/`Right` 3s, `Ctrl+Left`/`Right` 60s), Prev / Next Track
  - Sound Volume (`0–150%`, `Up`/`Down`) + Mute (`M`)
  - Live Video Brightness Adjustment (`0.5x–1.8x`, `Shift+Up`/`Down`, reset `Shift+R`)
  - Audio Track (`B`), Built-In & External Subtitle Selector (`V`, `+Sub` `.srt`/`.ass`/`.vtt`), Playback Speed (`[`/`]`/`=`), Fullscreen (`F` / `F11`), and Close (`S`)
- **Minimal Torrent Downloader**: Download torrents to a chosen folder directly via `magnet:?` links (or Windows `magnet:` protocol handling), with persistent queue, Pause / Resume / Remove, live speeds/progress, Open Folder, and instant playback.

### Download & Install on Windows

1. **Direct Setup Installer (`v2.0.0`)**: Download `MyTorrent-Setup-2.0.0.exe` from [GitHub Releases](https://github.com/Hurley2017/Magnet2Torrent/releases/tag/v2.0.0).
2. **Or PowerShell One-Liner (`iex`)**:
   ```powershell
   irm https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.ps1 | iex
   ```

### Build Windows App & Setup Installer from Source

```powershell
cd windows
dotnet test MyTorrent.sln -c Release
dotnet publish MyTorrent/MyTorrent.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false
ISCC.exe installer\MyTorrent.iss
```

---

## 🌐 Web Application (`web/`)

The Web portal provides fast browser search with Next.js App Router serverless API routes ready for **Vercel**, plus direct download link for the Windows native installer:

- **Concurrent Provider Search** (`/api/search`) across all 9 public sources with live fetch counts & up/down ledger
- **Automatic Movie & Series Details**: Fetches poster artwork, IMDb rating, runtime, genres, and synopsis
- **On-Demand Magnet Resolution** (`/api/magnet`) with SSRF allowlist protection
- **One-Click Windows `Download App`** button in header + expandable info strip

```bash
cd web
npm install
npm run dev
```

*(When connecting this repository in the Vercel dashboard, set **Root Directory** to `web`.)*

---

## ⚖️ License

Distributed under the **MIT License**. See [LICENSE](LICENSE) for more information.
