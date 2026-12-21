'use client';

import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import {
  PROVIDERS,
  type MediaMetadata,
  type ProviderStat,
  type SearchResponse,
  type TorrentResult,
} from '@/lib/catalog';
import { AdvisoryBanner } from './AdvisoryBanner';

const TERMS_STORAGE_KEY = 'mytorrent_terms_accepted_v1';
const DESKTOP_RELEASES_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest';
// Release workflow publishes version-less aliases of every installer so these
// `releases/latest/download/` links stay valid across future releases.
const WINDOWS_SETUP_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-Setup-win-x64.exe';
const MACOS_ARM64_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-osx-arm64.dmg';
const MACOS_X64_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-osx-x64.dmg';
const LINUX_X64_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.AppImage';
const LINUX_DEB_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.deb';
const LINUX_SNAP_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.snap';
const LINUX_TAR_URL =
  'https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.tar.gz';

type InstallCliOs = 'windows' | 'macos' | 'linux' | 'source';

interface InstallMethodOption {
  id: string;
  label: string;
  title: string;
  command: string;
  note?: string;
  downloadUrl?: string;
  downloadLabel?: string;
}

const INSTALL_ENVIRONMENTS: Record<
  InstallCliOs,
  { label: string; methods: InstallMethodOption[] }
> = {
  windows: {
    label: 'Windows',
    methods: [
      {
        id: 'ps-iex',
        label: 'PowerShell (iex)',
        title: 'Windows PowerShell One-Liner (irm | iex)',
        command:
          'irm https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.ps1 | iex',
        note: 'Downloads and launches the latest Windows x64 Inno Setup installer cleanly.',
        downloadUrl: WINDOWS_SETUP_URL,
        downloadLabel: 'Download .exe',
      },
      {
        id: 'scoop',
        label: 'Scoop',
        title: 'Windows Scoop Package Manager',
        command:
          'scoop bucket add mytorrent https://github.com/Hurley2017/Magnet2Torrent && scoop install mytorrent',
        note: 'Installs cleanly via bucket/mytorrent.json without UAC prompts and exposes the mytorrent shim.',
      },
    ],
  },
  macos: {
    label: 'macOS',
    methods: [
      {
        id: 'brew',
        label: 'Homebrew (brew)',
        title: 'macOS Homebrew Cask',
        command:
          'brew tap hurley2017/mytorrent https://github.com/Hurley2017/Magnet2Torrent.git && brew install --cask hurley2017/mytorrent/mytorrent',
        note: 'Supports Apple Silicon (arm64) and Intel (x64) Macs directly via Casks/mytorrent.rb.',
      },
      {
        id: 'mac-curl',
        label: 'Shell (curl)',
        title: 'macOS POSIX Shell Installer (No Homebrew required)',
        command:
          'curl -fsSL https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.sh | bash',
        note: 'Auto-detects Apple Silicon / Intel, mounts the latest .dmg, and installs MyTorrent.app into /Applications.',
      },
    ],
  },
  linux: {
    label: 'Linux',
    methods: [
      {
        id: 'snap',
        label: 'Snap',
        title: 'Linux Snap Store / Package',
        command: 'sudo snap install mytorrent',
        note: 'Or install the release .snap directly: curl -fsSL https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.snap -o /tmp/mytorrent.snap && sudo snap install /tmp/mytorrent.snap --dangerous',
        downloadUrl: LINUX_SNAP_URL,
        downloadLabel: 'Download .snap',
      },
      {
        id: 'linux-curl',
        label: 'Shell (curl)',
        title: 'Universal Linux Installer (Arch / Fedora / Debian / WSLg)',
        command:
          'curl -fsSL https://raw.githubusercontent.com/Hurley2017/Magnet2Torrent/main/install.sh | bash',
        note: 'No root or snapd needed. Installs AppImage to ~/.local/bin/mytorrent with desktop icon & magnet: protocol support.',
      },
      {
        id: 'deb',
        label: 'Debian / Ubuntu (.deb)',
        title: 'Debian, Ubuntu, Linux Mint & Pop!_OS (.deb)',
        command:
          'curl -fsSL https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.deb -o /tmp/mytorrent.deb && sudo apt install -y /tmp/mytorrent.deb',
        downloadUrl: LINUX_DEB_URL,
        downloadLabel: 'Download .deb',
      },
      {
        id: 'appimage',
        label: 'AppImage (CLI)',
        title: 'Portable Linux x64 AppImage',
        command:
          'curl -fsSL https://github.com/Hurley2017/Magnet2Torrent/releases/latest/download/MyTorrent-linux-x64.AppImage -o mytorrent.AppImage && chmod +x mytorrent.AppImage && ./mytorrent.AppImage',
        downloadUrl: LINUX_X64_URL,
        downloadLabel: 'Download .AppImage',
      },
    ],
  },
  source: {
    label: 'From Source',
    methods: [
      {
        id: 'dotnet',
        label: '.NET 10 SDK',
        title: 'Build & Run from Source (Windows · macOS · Linux)',
        command:
          'git clone https://github.com/Hurley2017/Magnet2Torrent.git && cd Magnet2Torrent && dotnet run --project desktop/MyTorrent.Desktop',
        note: 'Requires .NET 10 SDK. Stage native libmpv once with ./desktop/scripts/fetch-libmpv.sh (macOS/Linux) or fetch-libmpv.ps1 (Windows).',
      },
    ],
  },
};

const QUICK_STARTER_QUERIES = [
  'Big Buck Bunny',
  'Sintel',
  'Ubuntu 24.04',
  'Tears of Steel',
];

const HIGH_DEF_REGEX = /\b(2160p|4k|uhd|1080p)\b/i;

type SortOption = 'best' | 'seeds' | 'size' | 'newest' | 'speed';

interface DetectedPlatform {
  os: InstallCliOs;
  label: string;
  url: string;
  hint: string;
}

function detectClientPlatform(): DetectedPlatform {
  if (typeof navigator === 'undefined') {
    return { os: 'windows', label: 'Download App', url: DESKTOP_RELEASES_URL, hint: 'Windows · macOS · Linux' };
  }
  const ua = navigator.userAgent.toLowerCase();
  if (ua.includes('mac')) {
    // Chrome/Safari/Firefox freeze `Intel Mac OS X` in navigator.userAgent on Apple Silicon Macs,
    // so default primary macOS CTA to Apple Silicon and point Intel users to All Platforms.
    return {
      os: 'macos',
      label: 'Download for Mac',
      url: MACOS_ARM64_URL,
      hint: 'macOS Apple Silicon (.dmg) · Intel in All OS modal',
    };
  }
  if (ua.includes('win')) {
    return {
      os: 'windows',
      label: 'Download for Windows',
      url: WINDOWS_SETUP_URL,
      hint: 'Windows x64 Installer (.exe)',
    };
  }
  if (ua.includes('linux')) {
    return {
      os: 'linux',
      label: 'Download for Linux',
      url: LINUX_X64_URL,
      hint: 'Linux x64 (.AppImage · Snap)',
    };
  }
  return {
    os: 'windows',
    label: 'Download App',
    url: DESKTOP_RELEASES_URL,
    hint: 'Windows · macOS · Linux',
  };
}

function seedClass(seeds: number): string {
  if (seeds >= 100) return 'border-emerald-500/70 bg-emerald-950/75 text-emerald-200';
  if (seeds >= 10) return 'border-emerald-700/70 bg-emerald-950/55 text-emerald-300';
  return 'border-emerald-800/60 bg-emerald-950/40 text-emerald-300';
}

function peerClass(): string {
  return 'border-amber-600/65 bg-amber-950/55 text-amber-300';
}

function computeSpeedTier(seeds: number): {
  tier: number;
  label: string;
  className: string;
} {
  if (seeds >= 50) {
    return {
      tier: 2,
      label: 'Speed: Fast',
      className: 'border-emerald-600/70 bg-emerald-950/60 text-emerald-200',
    };
  }
  if (seeds >= 10) {
    return {
      tier: 1,
      label: 'Speed: Moderate',
      className: 'border-amber-600/70 bg-amber-950/55 text-amber-200',
    };
  }
  return {
    tier: 0,
    label: 'Speed: Slow',
    className: 'border-red-800/70 bg-red-950/50 text-red-200',
  };
}

function formatStat(stat: ProviderStat): {
  badge: string;
  detail: string;
  className: string;
} {
  switch (stat.status) {
    case 'ok':
      return {
        badge: 'UP',
        detail: `${stat.count} hits · ${stat.durationMs}ms`,
        className: 'border-zinc-600 bg-zinc-800 text-white',
      };
    case 'empty':
      return {
        badge: '0',
        detail: `0 hits · ${stat.durationMs}ms`,
        className: 'border-zinc-800 bg-zinc-950 text-zinc-400',
      };
    case 'timeout':
      return {
        badge: 'DOWN',
        detail: 'Timed out',
        className: 'border-red-700/70 bg-red-950/60 text-red-300',
      };
    case 'error':
    default:
      return {
        badge: 'DOWN',
        detail: stat.error || 'Error',
        className: 'border-red-700/70 bg-red-950/60 text-red-300',
      };
  }
}

function setupDialogLightDismissFallback(dialog: HTMLDialogElement | null): () => void {
  if (!dialog || 'closedBy' in HTMLDialogElement.prototype) {
    return () => {};
  }
  let pressedOutside = false;
  const outside = (e: PointerEvent) => {
    const r = dialog.getBoundingClientRect();
    return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
  };
  const onDown = (e: PointerEvent) => {
    pressedOutside = outside(e);
  };
  const onUp = (e: PointerEvent) => {
    if (pressedOutside && outside(e)) {
      dialog.close();
    }
  };
  dialog.addEventListener('pointerdown', onDown);
  dialog.addEventListener('pointerup', onUp);
  return () => {
    dialog.removeEventListener('pointerdown', onDown);
    dialog.removeEventListener('pointerup', onUp);
  };
}

function MagnetIcon({ className = 'h-4 w-4' }: { className?: string }) {
  return (
    <svg
      aria-hidden="true"
      viewBox="0 0 32 32"
      fill="none"
      className={className}
    >
      <path
        d="M7.5 10.5V19a8.5 8.5 0 0 0 17 0v-8.5"
        stroke="#ef4444"
        strokeWidth="5.5"
        strokeLinecap="butt"
      />
      <path d="M4.75 3.5h5.5v5h-5.5zM21.75 3.5h5.5v5h-5.5z" fill="#a1a1aa" />
      <path d="M4.75 8.5h5.5v1.6h-5.5zM21.75 8.5h5.5v1.6h-5.5z" fill="#27272a" />
    </svg>
  );
}

function MediaDossier({ media }: { media: MediaMetadata }) {
  const [posterHidden, setPosterHidden] = useState(false);
  const [expanded, setExpanded] = useState(false);

  useEffect(() => {
    setPosterHidden(false);
    setExpanded(false);
  }, [media.name, media.poster]);

  const longDescription = (media.description?.length ?? 0) > 190;

  return (
    <section
      aria-label="Title dossier"
      className="border border-zinc-800 bg-[#101014]"
    >
      <div className="flex items-center justify-between border-b border-zinc-800 bg-zinc-950 px-4 py-2">
        <span className="font-mono text-[11px] font-bold tracking-widest text-red-400 uppercase">
          {media.type === 'movie' ? 'Movie Dossier' : 'Series Dossier'}
        </span>
        {media.rating && (
          <span className="bg-red-700 px-2 py-0.5 font-mono text-xs font-bold text-white">
            IMDb {media.rating}/10
          </span>
        )}
      </div>

      <div className="space-y-4 p-4">
        <div className="flex gap-4">
          {media.poster && !posterHidden && (
            <img
              src={media.poster}
              alt={`${media.name} poster`}
              width={96}
              height={144}
              onError={() => setPosterHidden(true)}
              className="h-[144px] w-[96px] shrink-0 border border-zinc-700 bg-zinc-950 object-cover"
            />
          )}
          <div className="min-w-0 space-y-2">
            <h2 className="text-lg leading-snug font-bold text-white">{media.name}</h2>
            <div className="flex flex-wrap gap-1.5 font-mono text-[11px] text-zinc-300">
              {media.year && (
                <span className="border border-zinc-800 bg-zinc-950 px-2 py-0.5">
                  {media.year}
                </span>
              )}
              {media.runtime && (
                <span className="border border-zinc-800 bg-zinc-950 px-2 py-0.5">
                  {media.runtime}
                </span>
              )}
              {media.seasonsCount && (
                <span className="border border-zinc-800 bg-zinc-950 px-2 py-0.5">
                  {media.seasonsCount}S{media.episodesCount ? ` · ${media.episodesCount}E` : ''}
                </span>
              )}
            </div>
            {media.genres.length > 0 && (
              <div className="flex flex-wrap gap-1">
                {media.genres.slice(0, 4).map((g) => (
                  <span
                    key={g}
                    className="border border-zinc-800 bg-black px-1.5 py-0.5 text-[10px] font-medium text-zinc-300 uppercase"
                  >
                    {g}
                  </span>
                ))}
              </div>
            )}
          </div>
        </div>

        {media.description && (
          <div className="space-y-1.5">
            <p className={`text-xs leading-relaxed text-zinc-300 ${expanded ? '' : 'line-clamp-3'}`}>
              {media.description}
            </p>
            {longDescription && (
              <button
                type="button"
                onClick={() => setExpanded((prev) => !prev)}
                className="font-mono text-[11px] font-semibold text-red-400 hover:text-red-300 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-red-500"
              >
                {expanded ? 'Show less' : 'Show more'}
              </button>
            )}
          </div>
        )}

        {(media.director?.length || media.cast?.length || media.awards || media.country) && (
          <dl className="space-y-1 border-t border-zinc-800 pt-3 text-xs text-zinc-400">
            {media.director && media.director.length > 0 && (
              <div>
                <dt className="inline font-semibold text-zinc-200">Director: </dt>
                <dd className="inline">{media.director.join(', ')}</dd>
              </div>
            )}
            {media.cast && media.cast.length > 0 && (
              <div>
                <dt className="inline font-semibold text-zinc-200">Cast: </dt>
                <dd className="inline">{media.cast.join(', ')}</dd>
              </div>
            )}
            {media.country && (
              <div>
                <dt className="inline font-semibold text-zinc-200">Country: </dt>
                <dd className="inline">{media.country}</dd>
              </div>
            )}
            {media.awards && (
              <div>
                <dt className="inline font-semibold text-zinc-200">Awards: </dt>
                <dd className="inline">{media.awards}</dd>
              </div>
            )}
          </dl>
        )}
      </div>
    </section>
  );
}

interface ResultRowProps {
  item: TorrentResult;
  rank: number;
  busy: boolean;
  copied: boolean;
  onCopy: (item: TorrentResult) => void;
  onLaunch: (item: TorrentResult) => void;
}

function ResultRow({ item, rank, busy, copied, onCopy, onLaunch }: ResultRowProps) {
  const speed = computeSpeedTier(item.seeds);

  return (
    <article className="p-4 transition hover:bg-zinc-900/60">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="min-w-0 flex-1">
          <div className="flex flex-wrap items-center gap-2 font-mono text-[11px] text-zinc-400">
            <span className="font-bold text-red-400">{String(rank).padStart(2, '0')}</span>
            <span>//</span>
            <span className="font-semibold text-zinc-200">{item.provider}</span>
            {item.isExactMatch && (
              <span className="border border-red-700/70 bg-red-950/70 px-1.5 py-0.5 text-[10px] font-bold text-red-300 uppercase">
                Match
              </span>
            )}
            {item.time && (
              <>
                <span>·</span>
                <span>{item.time}</span>
              </>
            )}
          </div>
          <h3 className="mt-1 text-sm leading-snug font-semibold text-white break-words sm:text-base">
            {item.title}
          </h3>
        </div>
      </div>

      <div className="mt-3 flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-2 font-mono text-xs">
          <span className="border border-zinc-700 bg-zinc-950 px-2 py-0.5 text-zinc-200">
            {item.size}
          </span>
          <span className={`border px-2 py-0.5 font-semibold ${seedClass(item.seeds)}`}>
            Seeds: {item.seeds}
          </span>
          <span className={`border px-2 py-0.5 font-semibold ${peerClass()}`}>
            Peers: {item.peers}
          </span>
          <span className={`border px-2 py-0.5 font-semibold ${speed.className}`}>
            {speed.label}
          </span>
        </div>

        <div className="flex items-center gap-2">
          <button
            type="button"
            disabled={busy}
            onClick={() => onCopy(item)}
            aria-label={`Copy magnet link for ${item.title}`}
            className={`min-h-[38px] rounded-md border px-3.5 py-1.5 font-mono text-[11px] font-semibold tracking-wider uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.08)] transition active:translate-y-px disabled:opacity-50 ${
              copied
                ? 'border-emerald-600 bg-emerald-950/80 text-emerald-200'
                : 'border-zinc-700 bg-zinc-900 text-zinc-100 hover:border-zinc-500 hover:bg-zinc-800 hover:text-white'
            }`}
          >
            {copied ? 'Copied ✓' : 'Copy'}
          </button>
          <button
            type="button"
            disabled={busy}
            onClick={() => onLaunch(item)}
            aria-label={`Open magnet link for ${item.title} in torrent client`}
            className="inline-flex min-h-[38px] items-center justify-center gap-2 rounded-md border border-red-700/80 bg-zinc-950 px-3.5 py-1.5 font-mono text-[11px] font-bold tracking-wider text-white uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.08),0_2px_10px_rgba(185,28,28,0.25)] transition hover:border-red-500 hover:bg-red-950/60 hover:shadow-[0_0_16px_rgba(220,38,38,0.4)] active:translate-y-px disabled:opacity-50"
          >
            {busy ? (
              <span className="font-mono text-[11px] text-red-300">Resolving…</span>
            ) : (
              <>
                <MagnetIcon className="h-4 w-4" />
                <span>Magnet</span>
              </>
            )}
          </button>
        </div>
      </div>
    </article>
  );
}

export function MagnetSearch() {
  const [termsAccepted, setTermsAccepted] = useState(false);
  const [checkboxChecked, setCheckboxChecked] = useState(false);
  const [pendingQueryAfterConsent, setPendingQueryAfterConsent] = useState<string | null>(null);

  const [query, setQuery] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [searchData, setSearchData] = useState<SearchResponse | null>(null);
  const [results, setResults] = useState<TorrentResult[]>([]);
  const [resolvingId, setResolvingId] = useState<string | null>(null);
  const [copiedId, setCopiedId] = useState<string | null>(null);
  const [launched, setLaunched] = useState<{ title: string; magnet: string } | null>(null);
  const [cliCmdCopied, setCliCmdCopied] = useState(false);
  const [installCliOs, setInstallCliOs] = useState<InstallCliOs>('windows');
  const [installMethodId, setInstallMethodId] = useState<string>('ps-iex');
  const [liveStatus, setLiveStatus] = useState('');

  // Search parity controls (Sort, Exact Match, HD, Provider, Inline Text Filter, Progressive Reveal)
  const [sortBy, setSortBy] = useState<SortOption>('best');
  const [filterExactOnly, setFilterExactOnly] = useState(false);
  const [filterHdOnly, setFilterHdOnly] = useState(false);
  const [selectedProvider, setSelectedProvider] = useState('All');
  const [inlineFilter, setInlineFilter] = useState('');
  const [visibleCount, setVisibleCount] = useState(20);

  const [platformCta, setPlatformCta] = useState<DetectedPlatform>({
    os: 'windows',
    label: 'Download App',
    url: DESKTOP_RELEASES_URL,
    hint: 'Windows · macOS · Linux',
  });

  const searchCacheRef = useRef<Map<string, SearchResponse>>(new Map());
  const internalNavCountRef = useRef(0);
  const searchAbortRef = useRef<AbortController | null>(null);
  const resultsTopRef = useRef<HTMLDivElement | null>(null);
  const platformsDialogRef = useRef<HTMLDialogElement | null>(null);
  const termsDialogRef = useRef<HTMLDialogElement | null>(null);

  const providerSelectId = useId();
  const sortSelectId = useId();
  const inlineFilterId = useId();

  useEffect(() => {
    const detected = detectClientPlatform();
    setPlatformCta(detected);
    setInstallCliOs(detected.os);
    setInstallMethodId(INSTALL_ENVIRONMENTS[detected.os].methods[0].id);
    const cleanPlatforms = setupDialogLightDismissFallback(platformsDialogRef.current);
    const cleanTerms = setupDialogLightDismissFallback(termsDialogRef.current);
    return () => {
      cleanPlatforms();
      cleanTerms();
      searchAbortRef.current?.abort();
    };
  }, []);

  const clearToHomeState = useCallback(() => {
    searchAbortRef.current?.abort();
    setQuery('');
    setLoading(false);
    setError(null);
    setSearchData(null);
    setResults([]);
    setLaunched(null);
    setVisibleCount(20);
    setFilterExactOnly(false);
    setFilterHdOnly(false);
    setSelectedProvider('All');
    setInlineFilter('');
  }, []);

  const runSearch = useCallback(async (q: string, pushHistory = true) => {
    const trimmed = q.trim();
    if (!trimmed) {
      setError('Please enter a search term.');
      return;
    }

    if (pushHistory && typeof window !== 'undefined') {
      const targetUrl = `/?${new URLSearchParams({ q: trimmed }).toString()}`;
      const currentUrl = window.location.pathname + window.location.search;
      if (currentUrl !== targetUrl) {
        window.history.pushState({ q: trimmed }, '', targetUrl);
        internalNavCountRef.current += 1;
      }
    }

    const cached = searchCacheRef.current.get(trimmed.toLowerCase());
    if (cached) {
      setQuery(cached.query);
      setSearchData(cached);
      setResults(cached.results);
      setVisibleCount(20);
      setError(null);
      setLaunched(null);
      setLiveStatus(`Loaded ${cached.results.length} cached results for ${cached.query}.`);
      return;
    }

    searchAbortRef.current?.abort();
    const controller = new AbortController();
    searchAbortRef.current = controller;

    setLoading(true);
    setError(null);
    setLaunched(null);
    setVisibleCount(20);
    setFilterExactOnly(false);
    setFilterHdOnly(false);
    setSelectedProvider('All');
    setInlineFilter('');

    try {
      const params = new URLSearchParams({ q: trimmed });
      const res = await fetch(`/api/search?${params.toString()}`, {
        signal: controller.signal,
      });
      const json = await res.json();
      if (!res.ok) {
        throw new Error(json.error || 'Search failed');
      }
      const typed = json as SearchResponse;
      searchCacheRef.current.set(trimmed.toLowerCase(), typed);
      setSearchData(typed);
      setResults(typed.results);
      setLiveStatus(`Found ${typed.results.length} results for ${typed.query}.`);
    } catch (err) {
      if (err instanceof DOMException && err.name === 'AbortError') {
        setLiveStatus('Search cancelled.');
        return;
      }
      setError(err instanceof Error ? err.message : 'Unable to reach search API.');
      setResults([]);
    } finally {
      if (searchAbortRef.current === controller) {
        setLoading(false);
      }
    }
  }, []);

  const handleGoHome = useCallback(() => {
    if (typeof window !== 'undefined') {
      const currentUrl = window.location.pathname + window.location.search;
      if (currentUrl !== '/') {
        window.history.pushState({ q: '' }, '', '/');
        internalNavCountRef.current += 1;
      }
    }
    clearToHomeState();
  }, [clearToHomeState]);

  const handleGoBack = useCallback(() => {
    if (typeof window !== 'undefined' && internalNavCountRef.current > 0) {
      internalNavCountRef.current -= 1;
      window.history.back();
      return;
    }
    handleGoHome();
  }, [handleGoHome]);

  useEffect(() => {
    const sp = new URLSearchParams(window.location.search);
    const urlQ = (sp.get('q') || '').trim();
    if (urlQ) setQuery(urlQ);

    try {
      if (window.localStorage.getItem(TERMS_STORAGE_KEY) === '1') {
        setTermsAccepted(true);
        if (urlQ) {
          runSearch(urlQ, false);
        }
      }
    } catch {
      // Storage unavailable; require explicit acceptance
    }
  }, [runSearch]);

  useEffect(() => {
    function onPopState() {
      const sp = new URLSearchParams(window.location.search);
      const urlQ = (sp.get('q') || '').trim();
      if (!urlQ) {
        clearToHomeState();
        return;
      }
      setQuery(urlQ);
      if (termsAccepted) {
        runSearch(urlQ, false);
      }
    }

    window.addEventListener('popstate', onPopState);
    return () => window.removeEventListener('popstate', onPopState);
  }, [clearToHomeState, runSearch, termsAccepted]);

  function persistTermsAccepted(nextQuery?: string | null) {
    try {
      window.localStorage.setItem(TERMS_STORAGE_KEY, '1');
    } catch {
      // Ignore storage failure
    }
    setTermsAccepted(true);
    setCheckboxChecked(true);
    termsDialogRef.current?.close();
    const targetQ = (nextQuery ?? pendingQueryAfterConsent ?? query).trim();
    setPendingQueryAfterConsent(null);
    if (targetQ) {
      runSearch(targetQ, true);
    }
  }

  function handleAcceptTermsModal(e: React.FormEvent) {
    e.preventDefault();
    if (!checkboxChecked) return;
    persistTermsAccepted(pendingQueryAfterConsent);
  }

  function handleResetTerms() {
    try {
      window.localStorage.removeItem(TERMS_STORAGE_KEY);
    } catch {
      // Ignore storage error
    }
    setCheckboxChecked(false);
    setTermsAccepted(false);
    clearToHomeState();
  }

  function triggerSearch(targetQuery: string) {
    const trimmed = targetQuery.trim();
    if (!trimmed) {
      setError('Please enter a search term.');
      return;
    }
    if (!termsAccepted) {
      setPendingQueryAfterConsent(trimmed);
      termsDialogRef.current?.showModal();
      return;
    }
    setQuery(trimmed);
    runSearch(trimmed, true);
  }

  function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    triggerSearch(query);
  }

  async function resolveMagnet(item: TorrentResult): Promise<string | null> {
    if (item.magnet && item.magnet.startsWith('magnet:')) {
      return item.magnet;
    }
    setResolvingId(item.id);
    setError(null);
    try {
      const res = await fetch('/api/magnet', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ magnet: item.magnet, desc: item.desc, title: item.title }),
      });
      const json = (await res.json()) as { magnet?: string; error?: string };
      if (!res.ok || !json.magnet) {
        throw new Error(json.error || 'Could not resolve magnet link');
      }
      setResults((prev) =>
        prev.map((r) => (r.id === item.id ? { ...r, magnet: json.magnet } : r))
      );
      return json.magnet;
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to fetch magnet link.');
      return null;
    } finally {
      setResolvingId(null);
    }
  }

  async function handleLaunch(item: TorrentResult) {
    const magnet = await resolveMagnet(item);
    if (!magnet) return;
    setLaunched({ title: item.title, magnet });
    setLiveStatus(`Opened magnet link for ${item.title}.`);
    const a = document.createElement('a');
    a.href = magnet;
    a.style.display = 'none';
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
  }

  async function handleCopy(item: TorrentResult) {
    const magnet = await resolveMagnet(item);
    if (!magnet) return;
    try {
      await navigator.clipboard.writeText(magnet);
      setCopiedId(item.id);
      setLiveStatus(`Copied magnet link for ${item.title}.`);
      setTimeout(() => setCopiedId((cur) => (cur === item.id ? null : cur)), 1800);
    } catch {
      setLaunched({ title: item.title, magnet });
    }
  }

  const activeEnvMethods = INSTALL_ENVIRONMENTS[installCliOs].methods;
  const activeInstallMethod =
    activeEnvMethods.find((m) => m.id === installMethodId) ?? activeEnvMethods[0];

  async function handleCopyCliInstall() {
    try {
      await navigator.clipboard.writeText(activeInstallMethod.command);
      setCliCmdCopied(true);
      setLiveStatus(`Copied ${activeInstallMethod.label} install command.`);
      setTimeout(() => setCliCmdCopied(false), 1800);
    } catch {
      // Fallback: command remains visible for manual copy
    }
  }

  const availableProviders = useMemo(() => {
    const names = new Set<string>();
    for (const r of results) {
      names.add(r.provider);
    }
    return ['All', ...Array.from(names)];
  }, [results]);

  const filteredAndSortedResults = useMemo(() => {
    let seq = results;
    if (filterExactOnly) {
      seq = seq.filter((r) => Boolean(r.isExactMatch));
    }
    if (filterHdOnly) {
      seq = seq.filter((r) => HIGH_DEF_REGEX.test(r.title));
    }
    if (selectedProvider !== 'All') {
      seq = seq.filter((r) => r.provider === selectedProvider);
    }
    if (inlineFilter.trim()) {
      const term = inlineFilter.trim().toLowerCase();
      seq = seq.filter(
        (r) =>
          r.title.toLowerCase().includes(term) ||
          r.provider.toLowerCase().includes(term)
      );
    }

    const sorted = [...seq];
    sorted.sort((a, b) => {
      switch (sortBy) {
        case 'seeds':
          return b.seeds - a.seeds;
        case 'size':
          return b.sizeBytes - a.sizeBytes;
        case 'newest':
          return b.time.localeCompare(a.time) || b.seeds - a.seeds;
        case 'speed': {
          const sa = computeSpeedTier(a.seeds).tier;
          const sb = computeSpeedTier(b.seeds).tier;
          return sb - sa || b.seeds - a.seeds;
        }
        case 'best':
        default:
          return Number(Boolean(b.isExactMatch)) - Number(Boolean(a.isExactMatch)) || b.seeds - a.seeds;
      }
    });
    return sorted;
  }, [filterExactOnly, filterHdOnly, inlineFilter, results, selectedProvider, sortBy]);

  const hasActiveFilters =
    filterExactOnly ||
    filterHdOnly ||
    selectedProvider !== 'All' ||
    inlineFilter.trim().length > 0;

  function resetAllFilters() {
    setFilterExactOnly(false);
    setFilterHdOnly(false);
    setSelectedProvider('All');
    setInlineFilter('');
    setVisibleCount(20);
  }

  const visibleItems = useMemo(
    () =>
      filteredAndSortedResults.slice(0, visibleCount).map((item, offset) => ({
        item,
        rank: offset + 1,
      })),
    [filteredAndSortedResults, visibleCount]
  );

  const { totalMatchedCount, pageMatched, pageOthers } = useMemo(() => {
    if (!searchData?.media) {
      return {
        totalMatchedCount: 0,
        pageMatched: [] as Array<{ item: TorrentResult; rank: number }>,
        pageOthers: visibleItems,
      };
    }
    const matchedTotal = filteredAndSortedResults.filter((r) => r.isExactMatch).length;
    return {
      totalMatchedCount: matchedTotal,
      pageMatched: visibleItems.filter((entry) => entry.item.isExactMatch),
      pageOthers: visibleItems.filter((entry) => !entry.item.isExactMatch),
    };
  }, [filteredAndSortedResults, searchData?.media, visibleItems]);

  const showSplitMediaGroups = Boolean(searchData?.media && totalMatchedCount > 0 && sortBy === 'best');

  return (
    <div className="min-h-screen bg-[#070709] text-white">
      <div className="sr-only" aria-live="polite">
        {liveStatus}
      </div>

      <AdvisoryBanner termsAccepted={termsAccepted} onResetTerms={handleResetTerms} />

      <main className="mx-auto max-w-6xl px-4 py-6 sm:px-6 sm:py-9">
        {/* Compact Editorial Masthead */}
        <header className="mb-6 flex flex-wrap items-center justify-between gap-4 border-b border-zinc-800 pb-5">
          <div>
            <p className="font-mono text-[11px] font-semibold tracking-[0.2em] text-red-400 uppercase">
              Distributed Magnet Search · {PROVIDERS.length} Sources
            </p>
            <h1 className="mt-1 text-3xl font-black tracking-tighter text-white sm:text-4xl">
              <a
                href="/"
                onClick={(e) => {
                  e.preventDefault();
                  handleGoHome();
                }}
                className="transition hover:text-zinc-200 focus-visible:outline-2 focus-visible:outline-offset-4 focus-visible:outline-red-500"
              >
                MY<span className="text-red-500">TORRENT</span>
              </a>
            </h1>
          </div>

          <div className="flex flex-wrap items-center gap-2.5">
            {(searchData || loading || error) && (
              <button
                type="button"
                onClick={handleGoBack}
                className="rounded-md border border-zinc-700 bg-zinc-900 px-3.5 py-2 font-mono text-xs font-semibold tracking-wide text-zinc-100 uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.08)] transition hover:border-red-600 hover:bg-zinc-800 hover:text-white active:translate-y-px"
              >
                Back
              </button>
            )}
            <a
              href={platformCta.url}
              target="_blank"
              rel="noopener noreferrer"
              title={platformCta.hint}
              className="rounded-md bg-gradient-to-b from-red-600 to-red-700 px-3.5 py-2 font-mono text-xs font-bold tracking-wide text-white uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.2)] transition hover:from-red-500 hover:to-red-600 focus-visible:outline-2 focus-visible:outline-red-500"
            >
              {platformCta.label}
            </a>
            <button
              type="button"
              onClick={() => platformsDialogRef.current?.showModal()}
              className="rounded-md border border-zinc-700 bg-zinc-900 px-3 py-2 font-mono text-xs font-semibold tracking-wide text-zinc-100 uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.08)] transition hover:border-zinc-500 hover:bg-zinc-800 hover:text-white focus-visible:outline-2 focus-visible:outline-red-500"
            >
              v4.3.0 · All OS
            </button>
            <a
              href="https://github.com/Hurley2017/Magnet2Torrent"
              target="_blank"
              rel="noopener noreferrer"
              className="rounded-md border border-zinc-700 bg-zinc-900 px-3 py-2 font-mono text-xs font-semibold tracking-wide text-zinc-100 uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.08)] transition hover:border-red-600 hover:bg-zinc-800 hover:text-white focus-visible:outline-2 focus-visible:outline-red-500"
            >
              GitHub
            </a>
          </div>
        </header>

        {/* Compact Non-Blocking Consent Bar (<10% viewport) when not yet accepted */}
        {!termsAccepted && (
          <aside
            aria-label="Terms confirmation"
            className="mb-5 flex flex-wrap items-center justify-between gap-3 border border-red-900/60 bg-[#120d10] px-4 py-2.5 text-xs text-zinc-200"
          >
            <p className="min-w-0 flex-1">
              <strong className="font-semibold text-white">Legal P2P Only:</strong>{' '}
              Confirm responsible, non-infringing usage before searching public indexes.
            </p>
            <div className="flex shrink-0 items-center gap-2">
              <button
                type="button"
                onClick={() => termsDialogRef.current?.showModal()}
                className="rounded border border-zinc-700 bg-zinc-900 px-3 py-1.5 font-mono text-[11px] font-semibold text-zinc-200 uppercase transition hover:border-zinc-500 hover:text-white"
              >
                Read Policy
              </button>
              <button
                type="button"
                onClick={() => persistTermsAccepted()}
                className="rounded bg-red-700 px-3 py-1.5 font-mono text-[11px] font-bold text-white uppercase transition hover:bg-red-600"
              >
                Accept &amp; Unlock
              </button>
            </div>
          </aside>
        )}

        {/* Semantic Search Command Bar */}
        <search aria-label="Search torrents" className="mb-7">
          <form
            onSubmit={handleSubmit}
            className="flex flex-col border border-zinc-700 bg-[#101014] p-1.5 transition focus-within:border-red-600 sm:flex-row sm:items-stretch"
          >
            <label htmlFor="torrent-search" className="sr-only">
              Search torrents
            </label>
            <div className="flex min-w-0 flex-1 items-center">
              <input
                id="torrent-search"
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="Enter title (e.g. Ubuntu 24.04, Big Buck Bunny, Sintel)..."
                className="min-w-0 flex-1 bg-transparent px-4 py-3 text-sm text-white placeholder-zinc-400 focus:outline-none sm:text-base"
              />
              {query.length > 0 && (
                <button
                  type="button"
                  onClick={() => setQuery('')}
                  aria-label="Clear search query"
                  className="mr-2 inline-flex h-8 w-8 shrink-0 items-center justify-center rounded border border-zinc-800 bg-zinc-900 font-mono text-xs text-zinc-300 transition hover:border-zinc-600 hover:text-white"
                >
                  ×
                </button>
              )}
            </div>
            {loading ? (
              <button
                type="button"
                onClick={() => {
                  searchAbortRef.current?.abort();
                  setLoading(false);
                }}
                className="min-h-[46px] min-w-[140px] rounded-md border border-zinc-600 bg-zinc-900 px-6 py-3 font-mono text-xs font-bold tracking-widest text-zinc-100 uppercase transition hover:border-red-600 hover:text-white active:translate-y-px"
              >
                Cancel
              </button>
            ) : (
              <button
                type="submit"
                className="min-h-[46px] min-w-[140px] rounded-md bg-gradient-to-b from-red-600 to-red-700 px-6 py-3 font-mono text-xs font-bold tracking-widest text-white uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.22),0_2px_12px_rgba(185,28,28,0.4)] transition hover:from-red-500 hover:to-red-600 hover:shadow-[inset_0_1px_0_rgba(255,255,255,0.25),0_4px_20px_rgba(220,38,38,0.5)] active:translate-y-px"
              >
                Search
              </button>
            )}
          </form>
        </search>

        {/* Error Alert */}
        {error && (
          <div
            role="alert"
            className="mb-6 flex items-center justify-between border border-red-700 bg-red-950/60 px-4 py-3 text-sm text-red-200"
          >
            <span>{error}</span>
            <button
              type="button"
              onClick={() => setError(null)}
              className="ml-3 rounded border border-red-700 bg-red-900/60 px-3 py-1 font-mono text-xs font-semibold text-white uppercase transition hover:bg-red-800"
            >
              Dismiss
            </button>
          </div>
        )}

        {/* Pre-Search Home: Project Description + v4.3.0 Overview + Starters + Index Roster */}
        {!loading && !searchData && (
          <div className="space-y-8">
            <section
              aria-label="About MyTorrent and v4.3.0 overview"
              className="border border-zinc-800 bg-[#0e0e13] p-5"
            >
              <div className="flex flex-wrap items-start justify-between gap-4">
                <div className="min-w-0 flex-1 space-y-2">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="bg-red-700 px-2 py-0.5 font-mono text-[10px] font-bold tracking-widest text-white uppercase">
                      Release v4.3.0
                    </span>
                    <span className="border border-zinc-700 bg-zinc-900 px-2 py-0.5 font-mono text-[10px] font-semibold tracking-wider text-zinc-300 uppercase">
                      Dark Cinema UI + Web Portal &amp; P2P Client
                    </span>
                  </div>
                  <h2 className="text-base font-bold tracking-tight text-white sm:text-lg">
                    Search 11 Public Indexes — Revamped Dark Cinema Library &amp; GPU Player on Any OS
                  </h2>
                  <p className="max-w-3xl text-xs leading-relaxed text-zinc-300 sm:text-sm">
                    <strong className="font-semibold text-white">MyTorrent Web</strong> aggregates real-time search results
                    across {PROVIDERS.length} public BitTorrent sources directly from Next.js serverless routes, pairs matches
                    with Cinemeta &amp; TVMaze dossiers, and resolves verified{' '}
                    <code className="font-mono text-red-300">magnet:?</code> URIs with SSRF allowlist protection — storing zero
                    media on servers. Pair it with <strong className="font-semibold text-white">MyTorrent Desktop v4.3.0</strong>{' '}
                    for the new <strong className="font-semibold text-white">Dark Cinema UI</strong> revamp (by{' '}
                    <code className="font-mono text-zinc-200">@imsudip</code>): layered hover-lift poster cards with title
                    marquee, IMDb Library &amp; Continue Watching, seeder-first Stream/Download picker, and a sleek glass-capsule{' '}
                    <code className="font-mono text-zinc-200">libmpv</code> GPU player powered by{' '}
                    <code className="font-mono text-zinc-200">.NET 10</code>,{' '}
                    <code className="font-mono text-zinc-200">Avalonia 12</code>, and{' '}
                    <code className="font-mono text-zinc-200">MonoTorrent</code>.
                  </p>
                </div>

                <button
                  type="button"
                  onClick={() => platformsDialogRef.current?.showModal()}
                  className="shrink-0 rounded-md bg-gradient-to-b from-red-600 to-red-700 px-4 py-2 font-mono text-[11px] font-bold tracking-wider text-white uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.2)] transition hover:from-red-500 hover:to-red-600"
                >
                  Installers &amp; CLI
                </button>
              </div>

              <div className="mt-4 grid gap-2.5 border-t border-zinc-800/80 pt-4 text-xs sm:grid-cols-2 lg:grid-cols-4">
                <div className="border border-zinc-800 bg-[#121218] p-3">
                  <div className="font-mono text-[10px] font-bold tracking-wider text-red-400 uppercase">
                    01 // Dark Cinema UI
                  </div>
                  <p className="mt-1 text-zinc-300">
                    Unified dark-only theme, layered rounded shadow frames, crimson hover-lift cards &amp; smooth marquee titles across every view.
                  </p>
                </div>
                <div className="border border-zinc-800 bg-[#121218] p-3">
                  <div className="font-mono text-[10px] font-bold tracking-wider text-red-400 uppercase">
                    02 // IMDb Library &amp; Picker
                  </div>
                  <p className="mt-1 text-zinc-300">
                    Featured Spotlight, Movies/Series toggle, Continue Watching, Watchlist, procedural covers &amp; seeder-first Stream + Download.
                  </p>
                </div>
                <div className="border border-zinc-800 bg-[#121218] p-3">
                  <div className="font-mono text-[10px] font-bold tracking-wider text-red-400 uppercase">
                    03 // Glass-Capsule Player
                  </div>
                  <p className="mt-1 text-zinc-300">
                    Smooth <code className="font-mono text-zinc-200">180ms</code> HUD fade, uniform <code className="font-mono text-zinc-200">34px</code> pill controls, remaining-time toggle, <code className="font-mono text-zinc-200">4px</code> bars &amp; Live Save.
                  </p>
                </div>
                <div className="border border-zinc-800 bg-[#121218] p-3">
                  <div className="font-mono text-[10px] font-bold tracking-wider text-red-400 uppercase">
                    04 // Every Environment
                  </div>
                  <p className="mt-1 text-zinc-300">
                    Install in seconds via <code className="font-mono text-zinc-200">iex</code>,{' '}
                    <code className="font-mono text-zinc-200">scoop</code>,{' '}
                    <code className="font-mono text-zinc-200">brew</code>,{' '}
                    <code className="font-mono text-zinc-200">snap</code>,{' '}
                    <code className="font-mono text-zinc-200">.deb</code>, <code className="font-mono text-zinc-200">curl</code>, or{' '}
                    <code className="font-mono text-zinc-200">dotnet</code>.
                  </p>
                </div>
              </div>
            </section>

            <section aria-label="Public-domain starter queries" className="space-y-2.5">
              <h2 className="font-mono text-xs font-bold tracking-widest text-zinc-300 uppercase">
                Public-Domain &amp; Open-Source Examples
              </h2>
              <div className="flex flex-wrap gap-2">
                {QUICK_STARTER_QUERIES.map((example) => (
                  <button
                    key={example}
                    type="button"
                    onClick={() => triggerSearch(example)}
                    className="rounded-full border border-zinc-700 bg-zinc-900 px-3.5 py-1.5 font-mono text-xs text-zinc-200 transition hover:border-red-500 hover:bg-zinc-800 hover:text-white"
                  >
                    {example}
                  </button>
                ))}
              </div>
            </section>

            <section aria-label="Active torrent index roster" className="space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h2 className="font-mono text-xs font-bold tracking-widest text-zinc-300 uppercase">
                  Active Index Roster
                </h2>
                <span className="font-mono text-[11px] text-zinc-400">
                  Searches across all {PROVIDERS.length} sources concurrently
                </span>
              </div>
              <div className="grid grid-cols-1 gap-px border border-zinc-800 bg-zinc-800 sm:grid-cols-2 lg:grid-cols-3">
                {PROVIDERS.map((p, idx) => (
                  <div key={p.name} className="bg-[#0e0e12] p-4">
                    <div className="flex items-center justify-between">
                      <span className="font-mono text-xs font-bold text-red-400">
                        {String(idx + 1).padStart(2, '0')}
                      </span>
                      <span className="border border-zinc-700 bg-zinc-900 px-2 py-0.5 font-mono text-[10px] font-semibold text-zinc-200 uppercase">
                        Ready
                      </span>
                    </div>
                    <h3 className="mt-2 text-sm font-bold text-white">{p.name}</h3>
                    <p className="mt-1 text-xs text-zinc-400">{p.description}</p>
                  </div>
                ))}
              </div>
            </section>
          </div>
        )}

        {/* Loading State */}
        {loading && (
          <div
            role="status"
            aria-live="polite"
            className="border border-zinc-800 bg-[#0e0e12] py-16 text-center"
          >
            <p className="font-mono text-sm font-bold tracking-wider text-white uppercase">
              Querying {PROVIDERS.length} Sources…
            </p>
            <p className="mt-1.5 text-xs text-zinc-400">
              Aggregating results and sorting by highest seeders
            </p>
          </div>
        )}

        {/* Post-Search Split Workspace */}
        {!loading && searchData && (
          <div ref={resultsTopRef} className="grid gap-6 lg:grid-cols-12 lg:items-start">
            {/* Left Sidebar Rail: Media Dossier + Interactive Source Ledger */}
            <aside className="space-y-6 lg:sticky lg:top-6 lg:col-span-4">
              {searchData.media && <MediaDossier media={searchData.media} />}

              <section
                aria-label="Source status and fetch breakdown"
                className="border border-zinc-800 bg-[#101014]"
              >
                <div className="flex items-center justify-between border-b border-zinc-800 bg-zinc-950 px-4 py-2.5">
                  <h2 className="font-mono text-[11px] font-bold tracking-widest text-zinc-200 uppercase">
                    Source Ledger
                  </h2>
                  <span className="font-mono text-[11px] text-red-400">
                    {searchData.durationMs}ms
                  </span>
                </div>

                <ul className="divide-y divide-zinc-800/80">
                  {searchData.providerStats.map((stat) => {
                    const info = formatStat(stat);
                    const isSelected = selectedProvider === stat.name;
                    return (
                      <li key={stat.name}>
                        <button
                          type="button"
                          onClick={() =>
                            setSelectedProvider((cur) => (cur === stat.name ? 'All' : stat.name))
                          }
                          aria-pressed={isSelected}
                          className={`flex w-full items-center justify-between gap-3 px-4 py-2.5 text-left text-xs transition ${
                            isSelected ? 'bg-red-950/35' : 'hover:bg-zinc-900/60'
                          }`}
                        >
                          <div className="min-w-0">
                            <div className="font-semibold text-white">{stat.name}</div>
                            <div className="font-mono text-[11px] text-zinc-400">
                              {info.detail}
                            </div>
                          </div>
                          <span
                            className={`shrink-0 border px-2 py-0.5 font-mono text-[10px] font-bold tracking-wider uppercase ${info.className}`}
                          >
                            {info.badge}
                          </span>
                        </button>
                      </li>
                    );
                  })}
                </ul>
              </section>
            </aside>

            {/* Right Results Feed */}
            <section aria-label="Search results" className="space-y-5 lg:col-span-8">
              {/* Filter & Sort Toolbar */}
              {results.length > 0 && (
                <div className="flex flex-wrap items-center justify-between gap-3 border border-zinc-800 bg-[#101014] p-3">
                  <div className="flex flex-wrap items-center gap-2">
                    <button
                      type="button"
                      aria-pressed={filterExactOnly}
                      onClick={() => setFilterExactOnly((v) => !v)}
                      className={`rounded-full border px-3 py-1 font-mono text-[11px] font-semibold transition ${
                        filterExactOnly
                          ? 'border-red-500 bg-red-950/70 text-red-200'
                          : 'border-zinc-700 bg-zinc-900 text-zinc-300 hover:border-zinc-500 hover:text-white'
                      }`}
                    >
                      Exact Match
                    </button>
                    <button
                      type="button"
                      aria-pressed={filterHdOnly}
                      onClick={() => setFilterHdOnly((v) => !v)}
                      className={`rounded-full border px-3 py-1 font-mono text-[11px] font-semibold transition ${
                        filterHdOnly
                          ? 'border-red-500 bg-red-950/70 text-red-200'
                          : 'border-zinc-700 bg-zinc-900 text-zinc-300 hover:border-zinc-500 hover:text-white'
                      }`}
                    >
                      4K / 1080p
                    </button>

                    <label htmlFor={inlineFilterId} className="sr-only">
                      Filter results by keyword
                    </label>
                    <input
                      id={inlineFilterId}
                      type="search"
                      value={inlineFilter}
                      onChange={(e) => setInlineFilter(e.target.value)}
                      placeholder="Filter results…"
                      className="h-8 w-40 rounded border border-zinc-700 bg-zinc-950 px-2.5 text-xs text-white placeholder-zinc-400 focus:border-red-500 focus:outline-none"
                    />

                    {hasActiveFilters && (
                      <button
                        type="button"
                        onClick={resetAllFilters}
                        className="rounded border border-zinc-700 bg-zinc-900 px-2.5 py-1 font-mono text-[11px] text-red-300 transition hover:border-red-500 hover:text-white"
                      >
                        Reset
                      </button>
                    )}
                  </div>

                  <div className="flex flex-wrap items-center gap-2 font-mono text-xs">
                    <label htmlFor={providerSelectId} className="sr-only">
                      Provider
                    </label>
                    <select
                      id={providerSelectId}
                      value={selectedProvider}
                      onChange={(e) => setSelectedProvider(e.target.value)}
                      className="h-8 rounded border border-zinc-700 bg-zinc-950 px-2 text-xs text-zinc-200 focus:border-red-500 focus:outline-none"
                    >
                      {availableProviders.map((p) => (
                        <option key={p} value={p}>
                          {p === 'All' ? 'All Sources' : p}
                        </option>
                      ))}
                    </select>

                    <label htmlFor={sortSelectId} className="text-[11px] text-zinc-400">
                      Sort:
                    </label>
                    <select
                      id={sortSelectId}
                      value={sortBy}
                      onChange={(e) => setSortBy(e.target.value as SortOption)}
                      className="h-8 rounded border border-zinc-700 bg-zinc-950 px-2 text-xs text-zinc-200 focus:border-red-500 focus:outline-none"
                    >
                      <option value="best">Best Match</option>
                      <option value="seeds">Seeds</option>
                      <option value="size">Size</option>
                      <option value="newest">Newest</option>
                      <option value="speed">Speed</option>
                    </select>
                  </div>
                </div>
              )}

              {filteredAndSortedResults.length === 0 ? (
                <div className="border border-zinc-800 bg-[#101014] px-6 py-12 text-center">
                  <p className="text-sm font-bold text-white">
                    {results.length === 0
                      ? `No results found for “${searchData.query}”`
                      : 'No results match your active filters'}
                  </p>
                  <p className="mt-1 text-xs text-zinc-400">
                    {results.length === 0
                      ? 'Try different keywords or inspect source availability on the left.'
                      : 'Reset your filters to view all fetched hits.'}
                  </p>
                  {hasActiveFilters && results.length > 0 && (
                    <button
                      type="button"
                      onClick={resetAllFilters}
                      className="mt-4 rounded-md bg-red-700 px-4 py-2 font-mono text-xs font-bold text-white uppercase transition hover:bg-red-600"
                    >
                      Reset Filters
                    </button>
                  )}
                </div>
              ) : (
                <>
                  {showSplitMediaGroups ? (
                    <>
                      {pageMatched.length > 0 && (
                        <div>
                          <div className="mb-3 flex flex-wrap items-center justify-between gap-2 border-b border-red-800/60 pb-2.5">
                            <h2 className="font-mono text-xs font-bold tracking-widest text-white uppercase">
                              <span className="text-red-400">Matched: </span>
                              {searchData.media!.name} // {totalMatchedCount} Total
                            </h2>
                            <span className="font-mono text-[11px] text-zinc-400">
                              SHOWING {visibleItems.length} OF {filteredAndSortedResults.length}
                            </span>
                          </div>
                          <div className="divide-y divide-zinc-800 border border-zinc-800 bg-[#101014]">
                            {pageMatched.map(({ item, rank }) => (
                              <ResultRow
                                key={item.id}
                                item={item}
                                rank={rank}
                                busy={resolvingId === item.id}
                                copied={copiedId === item.id}
                                onCopy={handleCopy}
                                onLaunch={handleLaunch}
                              />
                            ))}
                          </div>
                        </div>
                      )}

                      {pageOthers.length > 0 && (
                        <div>
                          <div className="mb-3 flex flex-wrap items-center justify-between gap-2 border-b border-zinc-800 pb-2.5">
                            <h2 className="font-mono text-xs font-bold tracking-widest text-zinc-300 uppercase">
                              Rest of Search Results // {filteredAndSortedResults.length - totalMatchedCount} Total
                            </h2>
                            <span className="font-mono text-[11px] text-zinc-400">
                              HIGHEST SEEDERS FIRST
                            </span>
                          </div>
                          <div className="divide-y divide-zinc-800 border border-zinc-800 bg-[#101014]">
                            {pageOthers.map(({ item, rank }) => (
                              <ResultRow
                                key={item.id}
                                item={item}
                                rank={rank}
                                busy={resolvingId === item.id}
                                copied={copiedId === item.id}
                                onCopy={handleCopy}
                                onLaunch={handleLaunch}
                              />
                            ))}
                          </div>
                        </div>
                      )}
                    </>
                  ) : (
                    <div>
                      <div className="mb-3 flex flex-wrap items-center justify-between gap-2 border-b border-zinc-800 pb-2.5">
                        <h2 className="font-mono text-xs font-bold tracking-widest text-zinc-200 uppercase">
                          Results // {visibleItems.length} of {filteredAndSortedResults.length} Shown ({searchData.totalRawHits} Raw)
                        </h2>
                        <span className="font-mono text-[11px] text-zinc-400">
                          SORTED BY {sortBy.toUpperCase()}
                        </span>
                      </div>
                      <div className="divide-y divide-zinc-800 border border-zinc-800 bg-[#101014]">
                        {visibleItems.map(({ item, rank }) => (
                          <ResultRow
                            key={item.id}
                            item={item}
                            rank={rank}
                            busy={resolvingId === item.id}
                            copied={copiedId === item.id}
                            onCopy={handleCopy}
                            onLaunch={handleLaunch}
                          />
                        ))}
                      </div>
                    </div>
                  )}

                  {/* Progressive Show More Controls (No Resize Jumps) */}
                  {visibleCount < filteredAndSortedResults.length && (
                    <div className="flex flex-wrap items-center justify-between gap-3 border border-zinc-800 bg-[#101014] px-4 py-3">
                      <p className="font-mono text-[11px] text-zinc-300">
                        SHOWING {visibleItems.length} OF {filteredAndSortedResults.length} RESULTS
                      </p>
                      <div className="flex items-center gap-2">
                        <button
                          type="button"
                          onClick={() => setVisibleCount((c) => c + 20)}
                          className="min-h-[36px] rounded-md border border-zinc-700 bg-zinc-900 px-3.5 py-1 font-mono text-[11px] font-semibold text-zinc-100 uppercase transition hover:border-zinc-500 hover:bg-zinc-800"
                        >
                          Show 20 More
                        </button>
                        <button
                          type="button"
                          onClick={() => setVisibleCount(filteredAndSortedResults.length)}
                          className="min-h-[36px] rounded-md border border-red-700/80 bg-red-950/60 px-3.5 py-1 font-mono text-[11px] font-semibold text-white uppercase transition hover:border-red-500 hover:bg-red-900/70"
                        >
                          Show All ({filteredAndSortedResults.length})
                        </button>
                      </div>
                    </div>
                  )}
                </>
              )}
            </section>
          </div>
        )}

        {/* Launched Magnet Bar */}
        {launched && (
          <div
            role="region"
            aria-label="Launched magnet link"
            className="mt-6 border border-red-700 bg-[#140e10] p-4"
          >
            <div className="flex flex-wrap items-center justify-between gap-3">
              <p className="text-xs font-semibold text-white sm:text-sm">
                <span className="font-mono text-red-400 uppercase">Magnet Ready // </span>
                {launched.title}
              </p>
              <div className="flex items-center gap-2">
                <a
                  href={launched.magnet}
                  className="rounded-md bg-gradient-to-b from-red-600 to-red-700 px-4 py-1.5 font-mono text-xs font-bold tracking-wider text-white uppercase transition hover:from-red-500 hover:to-red-600"
                >
                  Open Client
                </a>
                <button
                  type="button"
                  onClick={() => setLaunched(null)}
                  className="rounded-md border border-zinc-700 bg-zinc-900 px-3 py-1.5 font-mono text-xs font-semibold text-zinc-200 uppercase transition hover:bg-zinc-800"
                >
                  Close
                </button>
              </div>
            </div>
            <p className="mt-2 truncate font-mono text-[11px] text-zinc-300">
              {launched.magnet}
            </p>
          </div>
        )}

        <footer className="mt-14 border-t border-zinc-800 pt-5 text-center font-mono text-[11px] text-zinc-400">
          MYTORRENT // MIT LICENSE // STRICTLY FOR LEGAL &amp; OPEN-SOURCE P2P TRANSFERS
        </footer>
      </main>

      {/* Native Modal Dialog: Cross-Platform Desktop Installers */}
      <dialog
        ref={platformsDialogRef}
        aria-labelledby="platforms-dialog-title"
        {...({ closedby: 'any' } as Record<string, string>)}
        className="m-auto w-[min(92vw,640px)] border border-zinc-700 bg-[#101014] p-0 text-white shadow-2xl"
      >
        <div className="flex items-center justify-between border-b border-zinc-800 bg-zinc-950 px-5 py-3.5">
          <div>
            <span className="font-mono text-[10px] font-bold tracking-widest text-red-400 uppercase">
              Desktop v4.3.0
            </span>
            <h1 id="platforms-dialog-title" className="text-lg font-bold text-white">
              MyTorrent Cross-Platform App
            </h1>
          </div>
          <form method="dialog">
            <button
              type="submit"
              aria-label="Close platforms dialog"
              className="rounded border border-zinc-700 bg-zinc-900 px-2.5 py-1 font-mono text-xs text-zinc-200 uppercase transition hover:border-zinc-500 hover:text-white"
            >
              Close
            </button>
          </form>
        </div>

        <div className="space-y-4 p-5 text-xs text-zinc-300">
          <p className="leading-relaxed">
            Native <strong className="text-white">Windows, macOS &amp; Linux</strong> desktop app
            featuring the revamped <strong className="text-white">dark cinema UI</strong> (layered hover-lift
            cards with crimson glow &amp; title marquee), IMDb-backed <strong className="text-white">Library</strong>{' '}
            &amp; Continue Watching, seeder-first Stream/Download picker, progressive 11-source search,
            and a glass-capsule GPU <strong className="text-white">libmpv</strong> player with OTA{' '}
            <code>providers.json</code> updates.
          </p>

          <div className="grid gap-2 border border-zinc-800 bg-zinc-950 p-3 text-[11px] text-zinc-300 sm:grid-cols-2">
            <div>
              <span className="font-mono font-bold text-red-400">01 // </span>
              <strong className="text-white">Dark Cinema UI:</strong> Layered shadow frames, hover-lift cards &amp; marquee titles
            </div>
            <div>
              <span className="font-mono font-bold text-red-400">02 // </span>
              <strong className="text-white">Glass-Capsule Player:</strong> 180ms HUD fade, 34px pills, remaining-time toggle &amp; 4px bars
            </div>
            <div>
              <span className="font-mono font-bold text-red-400">03 // </span>
              <strong className="text-white">IMDb Library &amp; Picker:</strong> Spotlight, Watchlist, procedural covers &amp; seeder-first sort
            </div>
            <div>
              <span className="font-mono font-bold text-red-400">04 // </span>
              <strong className="text-white">11 OTA Sources + Inspector:</strong> Selective files, Peer Map, Trackers tab &amp; SSRF hardening
            </div>
          </div>

          <div className="grid gap-2.5 sm:grid-cols-2">
            <a
              href={WINDOWS_SETUP_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="flex items-center justify-between border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 font-mono text-xs font-semibold text-white transition hover:border-red-500"
            >
              <span>Windows (x64)</span>
              <span className="text-zinc-400">.exe</span>
            </a>
            <a
              href={MACOS_ARM64_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="flex items-center justify-between border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 font-mono text-xs font-semibold text-white transition hover:border-red-500"
            >
              <span>macOS (Apple Silicon)</span>
              <span className="text-zinc-400">.dmg</span>
            </a>
            <a
              href={MACOS_X64_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="flex items-center justify-between border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 font-mono text-xs font-semibold text-white transition hover:border-red-500"
            >
              <span>macOS (Intel)</span>
              <span className="text-zinc-400">.dmg</span>
            </a>
            <a
              href={LINUX_X64_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="flex items-center justify-between border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 font-mono text-xs font-semibold text-white transition hover:border-red-500"
            >
              <span>Linux (x64)</span>
              <span className="text-zinc-400">.AppImage</span>
            </a>
            <a
              href={LINUX_DEB_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="flex items-center justify-between border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 font-mono text-xs font-semibold text-white transition hover:border-red-500"
            >
              <span>Debian / Ubuntu</span>
              <span className="text-zinc-400">.deb</span>
            </a>
            <a
              href={LINUX_TAR_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="flex items-center justify-between border border-zinc-700 bg-zinc-950 px-3.5 py-2.5 font-mono text-xs font-semibold text-white transition hover:border-red-500"
            >
              <span>Linux Portable</span>
              <span className="text-zinc-400">.tar.gz</span>
            </a>
          </div>

          <div className="space-y-3 border border-zinc-800 bg-zinc-950 p-3.5">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="font-mono text-[10px] font-bold tracking-wider text-zinc-400 uppercase">
                {activeInstallMethod.title}
              </div>
              <div className="inline-flex flex-wrap rounded border border-zinc-800 bg-zinc-900 p-0.5 font-mono text-[10px] uppercase">
                {(['windows', 'macos', 'linux', 'source'] as InstallCliOs[]).map((osKey) => (
                  <button
                    key={osKey}
                    type="button"
                    onClick={() => {
                      setInstallCliOs(osKey);
                      setInstallMethodId(INSTALL_ENVIRONMENTS[osKey].methods[0].id);
                      setCliCmdCopied(false);
                    }}
                    className={`rounded px-2 py-0.5 font-semibold transition ${
                      installCliOs === osKey
                        ? 'bg-red-700 text-white'
                        : 'text-zinc-400 hover:text-white'
                    }`}
                  >
                    {INSTALL_ENVIRONMENTS[osKey].label}
                  </button>
                ))}
              </div>
            </div>

            {activeEnvMethods.length > 1 && (
              <div className="flex flex-wrap gap-1.5">
                {activeEnvMethods.map((method) => (
                  <button
                    key={method.id}
                    type="button"
                    onClick={() => {
                      setInstallMethodId(method.id);
                      setCliCmdCopied(false);
                    }}
                    className={`rounded border px-2.5 py-1 font-mono text-[10px] font-semibold transition ${
                      activeInstallMethod.id === method.id
                        ? 'border-red-500 bg-red-950/60 text-white'
                        : 'border-zinc-800 bg-zinc-900 text-zinc-400 hover:border-zinc-600 hover:text-white'
                    }`}
                  >
                    {method.label}
                  </button>
                ))}
              </div>
            )}

            <div className="flex flex-col gap-2 sm:flex-row sm:items-center sm:justify-between">
              <code className="min-w-0 flex-1 overflow-x-auto rounded border border-zinc-900 bg-[#0a0a0d] px-2.5 py-2 font-mono text-[11px] text-white whitespace-nowrap">
                {activeInstallMethod.command}
              </code>
              <button
                type="button"
                onClick={handleCopyCliInstall}
                className="min-h-[36px] shrink-0 rounded-md border border-zinc-700 bg-zinc-900 px-3.5 py-1.5 font-mono text-[11px] font-bold tracking-wider text-white uppercase transition hover:border-red-600 hover:bg-zinc-800"
              >
                {cliCmdCopied ? 'Copied ✓' : 'Copy'}
              </button>
            </div>

            {(activeInstallMethod.note || activeInstallMethod.downloadUrl) && (
              <div className="flex flex-wrap items-center justify-between gap-2 border-t border-zinc-900 pt-2 font-mono text-[10px] text-zinc-400">
                <span className="min-w-0 flex-1 leading-relaxed">{activeInstallMethod.note}</span>
                {activeInstallMethod.downloadUrl && (
                  <a
                    href={activeInstallMethod.downloadUrl}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="shrink-0 text-red-400 underline underline-offset-2 hover:text-red-300"
                  >
                    {activeInstallMethod.downloadLabel ?? 'Direct Download'}
                  </a>
                )}
              </div>
            )}
          </div>

          <div className="flex items-center justify-between border-t border-zinc-800 pt-3 font-mono text-[11px] text-zinc-400">
            <span>Self-contained builds · No external runtime required</span>
            <a
              href={DESKTOP_RELEASES_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="text-red-400 underline underline-offset-4 hover:text-red-300"
            >
              All GitHub Releases
            </a>
          </div>
        </div>
      </dialog>

      {/* Native Modal Dialog: Legal Terms Consent */}
      <dialog
        ref={termsDialogRef}
        aria-labelledby="terms-dialog-title"
        {...({ closedby: 'any' } as Record<string, string>)}
        className="m-auto w-[min(92vw,560px)] border border-zinc-700 bg-[#0e0e12] p-0 text-white shadow-2xl"
      >
        <div className="flex items-center justify-between border-b border-zinc-800 bg-zinc-950 px-5 py-3.5">
          <div>
            <span className="inline-block bg-red-700 px-2 py-0.5 font-mono text-[10px] font-bold tracking-widest text-white uppercase">
              Required Consent
            </span>
            <h1 id="terms-dialog-title" className="mt-1 text-lg font-black tracking-tight text-white">
              Legal P2P Distribution Only
            </h1>
          </div>
          <form method="dialog">
            <button
              type="submit"
              aria-label="Close legal terms dialog"
              className="rounded border border-zinc-700 bg-zinc-900 px-2.5 py-1 font-mono text-xs text-zinc-200 uppercase transition hover:border-zinc-500 hover:text-white"
            >
              Cancel
            </button>
          </form>
        </div>

        <div className="space-y-4 p-5">
          <div className="divide-y divide-zinc-800 border border-zinc-800 bg-zinc-950 text-xs leading-relaxed text-zinc-300">
            <div className="p-3">
              <span className="mr-2 font-mono font-bold text-red-400">01 //</span>
              <strong className="text-white">No Piracy:</strong> Do not search, download, or
              distribute copyrighted files without explicit authorization.
            </div>
            <div className="p-3">
              <span className="mr-2 font-mono font-bold text-red-400">02 //</span>
              <strong className="text-white">Zero Hosting:</strong> No torrent files or media
              are hosted, stored, or cached by this application.
            </div>
            <div className="p-3">
              <span className="mr-2 font-mono font-bold text-red-400">03 //</span>
              <strong className="text-white">User Compliance:</strong> You assume sole legal
              responsibility for complying with applicable laws in your jurisdiction.
            </div>
          </div>

          <form onSubmit={handleAcceptTermsModal} className="space-y-3">
            <label
              htmlFor="accept-terms-checkbox"
              className="flex cursor-pointer items-start gap-3 border border-zinc-800 bg-zinc-950/90 p-3 text-xs text-zinc-200 transition hover:border-zinc-600"
            >
              <input
                id="accept-terms-checkbox"
                type="checkbox"
                autoFocus
                checked={checkboxChecked}
                onChange={(e) => setCheckboxChecked(e.target.checked)}
                className="mt-0.5 h-4 w-4 shrink-0 accent-red-600"
              />
              <span>
                I accept the{' '}
                <strong className="text-white">Legal Disclaimer &amp; Terms of Use</strong> and
                confirm I will use this tool solely for lawful transfers.
              </span>
            </label>

            <button
              type="submit"
              disabled={!checkboxChecked}
              className="w-full rounded-md bg-gradient-to-b from-red-600 to-red-700 px-5 py-3 font-mono text-xs font-bold tracking-wider text-white uppercase shadow-[inset_0_1px_0_rgba(255,255,255,0.22)] transition hover:from-red-500 hover:to-red-600 disabled:cursor-not-allowed disabled:from-zinc-800 disabled:to-zinc-800 disabled:text-zinc-400 disabled:shadow-none"
            >
              Accept Terms &amp; Continue
            </button>
          </form>
        </div>
      </dialog>
    </div>
  );
}
