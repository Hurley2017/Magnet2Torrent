# MyTorrent Web

Text-first editorial-console web portal for [MyTorrent](../README.md) built with **Next.js App Router**, **TypeScript**, and **Tailwind CSS**, deployed on **Vercel**.

> [!WARNING]
> **Anti-Piracy & Legal Advisory**: MyTorrent is strictly intended for legal, open-source, and public-domain P2P file sharing (such as Linux distributions and Creative Commons media). Do **not** use this software for copyright infringement or piracy. See [DISCLAIMER.md](../DISCLAIMER.md).

## Highlights

- **Mandatory Legal Gate**: Users must review and accept the anti-piracy terms of use before searching
- **11 Public Sources (`web/public/providers.json`)**: Concurrently searches ThePirateBay, Knaben, TorrentsCSV, LimeTorrents, InternetArchive, Nyaa, SubsPlease, 1337x, EZTV, **YTS**, and IMDb-backed **Torrentio**
- **Desktop-Parity Sorting & Filtering**: Sort by Best Match, Seeds, Size, Newest, or Speed; filter by Exact Match, 4K/1080p, source provider, or inline keyword
- **Interactive Source Ledger & Speed Badges**: Inspect hit counts/latency/status per provider (`UP`/`DOWN`/`0`) and filter directly from the sidebar
- **Automatic Movie & Series Dossier**: Fetches poster artwork, IMDb rating, year, runtime, genres, cast, and expandable synopsis
- **MyTorrent `v4.0.0` Cross-Platform Downloads**: OS-aware download CTA and all-platform installer modal for Windows (`x64`), macOS (`Apple Silicon` & `Intel`), and Linux (`AppImage`)
- **Pure Editorial Console UI**: Text-first split-workspace layout with dark red/zinc palette

## Local Development

```bash
cd web
npm install
npm run dev
```

Open [http://localhost:3000](http://localhost:3000).

## Deploy to Vercel

[![Deploy with Vercel](https://vercel.com/button)](https://vercel.com/new/clone?repository-url=https%3A%2F%2Fgithub.com%2FHurley2017%2FMagnet2Torrent&root-directory=web)
