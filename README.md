# 🧲 Magnet2Torrent (Windows Native App & Web)

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64%20%7C%20Web-red.svg)]()
[![GitHub Release](https://img.shields.io/github/v/release/Hurley2017/Magnet2Torrent)](https://github.com/Hurley2017/Magnet2Torrent/releases)

A lightweight **Windows-native desktop BitTorrent search, built-in stream player, and download client** (`windows/`), paired with a Next.js **Web search portal** (`web/`).

---

> [!WARNING]
> ### ⚠️ Anti-Piracy & Legal Advisory
> **Magnet2Torrent is developed strictly for legal, legitimate, and educational file distribution.**
> - The BitTorrent protocol is an open peer-to-peer networking protocol widely used for sharing open-source operating systems (e.g., Linux distributions), public-domain archives, Creative Commons media, and large open datasets.
> - **DO NOT USE THIS SOFTWARE FOR COPYRIGHT INFRINGEMENT OR PIRACY.**
> - The authors and contributors do not host, index, or distribute copyrighted content, and do not condone unauthorized copying or piracy of protected works.
> - Users are solely responsible for ensuring that they have the legal right or license to download or stream any content accessed through this software.
>
> For full details, please review the [Legal Disclaimer](DISCLAIMER.md).

---

## 🖥️ Windows Native Application (`windows/`)

Built with **.NET 8 WPF**, **MonoTorrent**, and embedded **LibVLCSharp** (`windows/Magnet2Torrent`), packaged as a self-contained Windows installer (`Magnet2Torrent-Setup-2.0.0.exe`) with zero external runtime or VLC install needed:

- **Search Torrents**: Concurrent aggregation across 9 public sources (`ThePirateBay`, `Knaben`, `TorrentsCSV`, `LimeTorrents`, `InternetArchive`, `Nyaa`, `SubsPlease`, `1337x`, `EZTV`) with automatic Movie/Series IMDb dossier, Matched-first sorting, source telemetry ledger, and green/amber peer badges.
- **Built-In Stream Player**: Directly streams streamable torrents (single videos or multi-episode packs) inside Magnet2Torrent's own media player with:
  - Play / Pause, Seek Timeline, Skip `-10s` / `+10s` / `+30s`, Prev / Next Track
  - Sound Volume (`0–150%`) + Mute
  - Live Video Brightness Adjustment (`0.5x–1.8x`)
  - Audio Track Switcher, Built-In & External Subtitle Selector (`+Sub` `.srt`/`.ass`/`.vtt`), Playback Speed, and Fullscreen (`F11`)
- **Minimal Torrent Downloader**: Download torrents to a chosen folder directly via `magnet:?` links (or Windows `magnet:` protocol handling), with persistent queue, Pause / Resume / Remove, live speeds/progress, Open Folder, and instant playback.

### Download & Install on Windows

1. **Direct Setup Installer (`v2.0.0`)**: Download `Magnet2Torrent-Setup-2.0.0.exe` from [GitHub Releases](https://github.com/Hurley2017/Magnet2Torrent/releases/tag/v2.0.0).
2. **Or PowerShell One-Liner (`iex`)**:
   ```powershell
   irm https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.ps1 | iex
   ```

### Build Windows App & Setup Installer from Source

```powershell
cd windows
dotnet test Magnet2Torrent.sln -c Release
dotnet publish Magnet2Torrent/Magnet2Torrent.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false
ISCC.exe installer\Magnet2Torrent.iss
```

---

## 🌐 Web Application (`web/`)

The Web portal provides fast browser search with Next.js App Router serverless API routes ready for **Vercel**, plus direct links to download the Windows native installer:

- **Concurrent Provider Search** (`/api/search`) across all 9 public sources with live fetch counts & up/down ledger
- **Automatic Movie & Series Details**: Fetches poster artwork, IMDb rating, runtime, genres, and synopsis
- **On-Demand Magnet Resolution** (`/api/magnet`) with SSRF allowlist protection
- **One-Click Windows Setup `.exe` Download** in header & promo strip

```bash
cd web
npm install
npm run dev
```

*(When connecting this repository in the Vercel dashboard, set **Root Directory** to `web`.)*

---

## ⚖️ License

Distributed under the **MIT License**. See [LICENSE](LICENSE) for more information.
