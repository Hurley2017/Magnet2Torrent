import * as cheerio from 'cheerio';
import type { AnyNode } from 'domhandler';
import {
  BUNDLED_PROVIDERS_CONFIG,
  type HtmlFieldRule,
  type ProviderDefinition,
  type ProvidersConfig,
  type ProviderStat,
  type TorrentResult,
} from './catalog';

const PROVIDER_TIMEOUT_MS = 3500;
const REMOTE_CONFIG_TTL_MS = 5 * 60 * 1000;

const USER_AGENT =
  'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';

let cachedRemoteConfig: { config: ProvidersConfig; loadedAt: number } | null = null;

/** Mirrors desktop `ProviderConfigManager.IsPrivateOrLoopbackHost`. */
export function isPrivateOrLoopbackHost(host: string): boolean {
  const h = host.trim().replace(/^\[|\]$/g, '').toLowerCase();
  if (!h) return true;
  if (h === 'localhost' || h.endsWith('.localhost') || h.endsWith('.local') || h.endsWith('.internal')) {
    return true;
  }

  const v4 = h.match(/^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/);
  if (v4) {
    const [a, b] = [Number(v4[1]), Number(v4[2])];
    return (
      a === 0 ||
      a === 10 ||
      a === 127 ||
      (a === 100 && b >= 64 && b <= 127) ||
      (a === 169 && b === 254) ||
      (a === 172 && b >= 16 && b <= 31) ||
      (a === 192 && b === 168) ||
      a >= 224
    );
  }

  if (h.includes(':')) {
    // IPv6 literal: loopback, unspecified, unique-local, link/site-local, multicast, v4-mapped
    if (h === '::' || h === '::1') return true;
    if (/^f[cd][0-9a-f]{2}:/.test(h)) return true; // fc00::/7
    if (/^fe[89ab][0-9a-f]:/.test(h)) return true; // fe80::/10
    if (/^fec[0-9a-f]:|^fed[0-9a-f]:|^fee[0-9a-f]:|^fef[0-9a-f]:/.test(h)) return true; // site-local
    if (/^ff[0-9a-f]{2}:/.test(h)) return true; // multicast
    const mapped = h.match(/^::ffff:(\d{1,3}(?:\.\d{1,3}){3})$/);
    if (mapped) return isPrivateOrLoopbackHost(mapped[1]);
    if (h.startsWith('::ffff:')) return true; // hex-form v4-mapped: reject conservatively
  }

  return false;
}

/** HTTPS-only, non-private/loopback host policy applied to every URL in a remote config. */
export function isAllowedRemoteUrl(candidate: unknown): boolean {
  if (typeof candidate !== 'string' || !candidate.trim()) return false;
  try {
    const url = new URL(candidate.replace(/\{\{\w+\}\}/g, 'x'));
    return url.protocol === 'https:' && !url.username && !url.password && !isPrivateOrLoopbackHost(url.hostname);
  } catch {
    return false;
  }
}

function areProviderUrlsAllowed(provider: unknown): boolean {
  if (!provider || typeof provider !== 'object') return false;
  const p = provider as Partial<ProviderDefinition>;
  if (typeof p.name !== 'string' || !p.name.trim()) return false;
  if (!isAllowedRemoteUrl(p.baseUrl)) return false;
  if (p.urlTemplate !== undefined && !isAllowedRemoteUrl(p.urlTemplate)) return false;
  if (p.movieUrlTemplate !== undefined && !isAllowedRemoteUrl(p.movieUrlTemplate)) return false;
  if (p.seriesUrlTemplate !== undefined && !isAllowedRemoteUrl(p.seriesUrlTemplate)) return false;
  if (p.mirrors !== undefined) {
    if (!Array.isArray(p.mirrors) || !p.mirrors.every((m) => isAllowedRemoteUrl(m))) return false;
  }
  return true;
}

function isValidProvidersConfig(candidate: unknown): candidate is ProvidersConfig {
  if (!candidate || typeof candidate !== 'object') return false;
  const cfg = candidate as Partial<ProvidersConfig>;
  const shapeOk =
    cfg.schemaVersion === 1 &&
    typeof cfg.version === 'string' &&
    Array.isArray(cfg.defaultTrackers) &&
    Array.isArray(cfg.allowedMagnetHosts) &&
    Array.isArray(cfg.providers) &&
    cfg.providers.length > 0 &&
    !!cfg.magnetResolver &&
    typeof cfg.magnetResolver.directMagnetSelector === 'string' &&
    typeof cfg.magnetResolver.rawMagnetRegex === 'string';
  if (!shapeOk) return false;

  // Same HTTPS / non-private host validation as the desktop ProviderConfigManager.
  const hostsOk = cfg.allowedMagnetHosts!.every(
    (h) => typeof h === 'string' && h.trim().length > 0 && !isPrivateOrLoopbackHost(h)
  );
  return hostsOk && cfg.providers!.every(areProviderUrlsAllowed);
}

export async function getActiveProvidersConfig(): Promise<ProvidersConfig> {
  const remoteUrl = process.env.PROVIDERS_CONFIG_URL?.trim();
  if (!remoteUrl || !isAllowedRemoteUrl(remoteUrl)) {
    return BUNDLED_PROVIDERS_CONFIG;
  }

  const now = Date.now();
  if (cachedRemoteConfig && now - cachedRemoteConfig.loadedAt < REMOTE_CONFIG_TTL_MS) {
    return cachedRemoteConfig.config;
  }

  try {
    const res = await fetch(remoteUrl, {
      headers: { Accept: 'application/json', 'User-Agent': USER_AGENT },
      signal: AbortSignal.timeout(2500),
      cache: 'no-store',
      // Never follow redirects: a 302 could point the config fetch at a private/loopback target.
      redirect: 'error',
    });
    if (res.ok) {
      const parsed: unknown = await res.json();
      if (isValidProvidersConfig(parsed)) {
        cachedRemoteConfig = { config: parsed, loadedAt: now };
        return parsed;
      }
    }
  } catch {
    // Fall back safely to bundled providers.json
  }

  return cachedRemoteConfig?.config ?? BUNDLED_PROVIDERS_CONFIG;
}

export function buildMagnet(
  infoHash: string,
  title: string,
  trackers: string[] = BUNDLED_PROVIDERS_CONFIG.defaultTrackers
): string {
  const cleanHash = infoHash.trim();
  const tr = trackers.map((t) => `tr=${encodeURIComponent(t)}`).join('&');
  return `magnet:?xt=urn:btih:${cleanHash}&dn=${encodeURIComponent(title)}&${tr}`;
}

export function humanizeSize(bytesInput: number | string): string {
  const bytes = typeof bytesInput === 'string' ? Number(bytesInput) : bytesInput;
  if (!Number.isFinite(bytes) || bytes <= 0) return 'N/A';
  const thresh = 1024;
  if (bytes < thresh) return `${bytes} B`;
  const units = ['KB', 'MB', 'GB', 'TB', 'PB'];
  let val = bytes;
  let u = -1;
  do {
    val /= thresh;
    ++u;
  } while (val >= thresh && u < units.length - 1);
  return `${val.toFixed(u >= 2 ? 2 : 1)} ${units[u]}`;
}

export function parseSizeToBytes(sizeStr: string): number {
  if (!sizeStr) return 0;
  const match = sizeStr.trim().match(/^([\d.,]+)\s*(b|kb|kib|mb|mib|gb|gib|tb|tib)?/i);
  if (!match) return 0;
  const num = parseFloat(match[1].replace(/,/g, ''));
  if (!Number.isFinite(num)) return 0;
  const unit = (match[2] || 'b').toLowerCase();
  const multipliers: Record<string, number> = {
    b: 1,
    kb: 1024,
    kib: 1024,
    mb: 1024 ** 2,
    mib: 1024 ** 2,
    gb: 1024 ** 3,
    gib: 1024 ** 3,
    tb: 1024 ** 4,
    tib: 1024 ** 4,
  };
  return Math.round(num * (multipliers[unit] ?? 1));
}

function parseIntSafe(val: unknown): number {
  if (typeof val === 'number') return Number.isFinite(val) ? Math.max(0, Math.floor(val)) : 0;
  if (typeof val === 'string') {
    const cleaned = val.replace(/,/g, '').trim();
    const n = parseInt(cleaned, 10);
    return Number.isFinite(n) ? Math.max(0, n) : 0;
  }
  return 0;
}

function parseNumberSafe(val: unknown): number {
  if (typeof val === 'number') return Number.isFinite(val) ? val : 0;
  if (typeof val === 'string') {
    const n = Number(val.trim());
    return Number.isFinite(n) ? n : 0;
  }
  return 0;
}

function asString(val: unknown): string {
  if (typeof val === 'string') return val;
  if (typeof val === 'number' || typeof val === 'boolean') return String(val);
  if (Array.isArray(val) && val.length > 0 && typeof val[0] === 'string') return val[0];
  return '';
}

function formatAgeFromEpoch(epochSec: number): string {
  if (!Number.isFinite(epochSec) || epochSec <= 0) return '';
  return new Date(epochSec * 1000).toISOString().slice(0, 10);
}

function formatTimeValue(raw: unknown, format?: string): string {
  if (format === 'unix') {
    return formatAgeFromEpoch(parseNumberSafe(raw));
  }
  const str = asString(raw).trim();
  if (!str) return '';
  if (format === 'isoDatePrefix') {
    return str.length >= 10 ? str.slice(0, 10) : str;
  }
  if (format === 'dateParse') {
    const dt = new Date(str);
    return Number.isNaN(dt.getTime()) ? '' : dt.toISOString().slice(0, 10);
  }
  return str;
}

async function fetchText(url: string, timeoutMs = PROVIDER_TIMEOUT_MS): Promise<string> {
  const res = await fetch(url, {
    headers: {
      'User-Agent': USER_AGENT,
      Accept: 'text/html,application/json,application/xhtml+xml;q=0.9,*/*;q=0.8',
      'Accept-Language': 'en-US,en;q=0.9',
    },
    signal: AbortSignal.timeout(timeoutMs),
    cache: 'no-store',
  });
  if (!res.ok) {
    throw new Error(`HTTP ${res.status}`);
  }
  return res.text();
}

async function fetchJson<T>(
  url: string,
  options: { method?: 'GET' | 'POST'; body?: string } = {},
  timeoutMs = PROVIDER_TIMEOUT_MS
): Promise<T> {
  const res = await fetch(url, {
    method: options.method || 'GET',
    headers: {
      'User-Agent': USER_AGENT,
      Accept: 'application/json',
      ...(options.body ? { 'Content-Type': 'application/json' } : {}),
    },
    body: options.body,
    signal: AbortSignal.timeout(timeoutMs),
    cache: 'no-store',
  });
  if (!res.ok) {
    throw new Error(`HTTP ${res.status}`);
  }
  return res.json() as Promise<T>;
}

function encodeProviderQuery(provider: ProviderDefinition, rawQuery: string): string {
  let effective = rawQuery.trim();
  if (provider.queryTransform) {
    effective = provider.queryTransform.replace(/\{\{rawQuery\}\}/g, effective);
  }
  if (provider.queryMode === 'slug') {
    effective = effective.replace(/\s+/g, '-');
  }
  return encodeURIComponent(effective);
}

function getByPath(obj: unknown, path?: string): unknown {
  if (!path) return obj;
  let cur: unknown = obj;
  for (const seg of path.split('.')) {
    if (!cur || typeof cur !== 'object') return undefined;
    cur = (cur as Record<string, unknown>)[seg];
  }
  return cur;
}

function resolveField(
  item: Record<string, unknown>,
  child: Record<string, unknown> | null,
  fieldExpr?: string
): unknown {
  if (!fieldExpr) return undefined;
  if (fieldExpr.startsWith('child.')) {
    return child ? getByPath(child, fieldExpr.slice('child.'.length)) : undefined;
  }
  return getByPath(item, fieldExpr);
}

function renderTemplate(
  template: string,
  vars: Record<string, string>,
  item: Record<string, unknown>,
  child: Record<string, unknown> | null
): string {
  return template.replace(/\{\{([^}]+)\}\}/g, (_, key: string) => {
    const k = key.trim();
    if (k in vars) return vars[k];
    return asString(resolveField(item, child, k));
  });
}

function substituteBodyTemplate(value: unknown, rawQuery: string): unknown {
  if (typeof value === 'string') {
    return value.replace(/\{\{rawQuery\}\}/g, rawQuery);
  }
  if (Array.isArray(value)) {
    return value.map((v) => substituteBodyTemplate(v, rawQuery));
  }
  if (value && typeof value === 'object') {
    const out: Record<string, unknown> = {};
    for (const [k, v] of Object.entries(value as Record<string, unknown>)) {
      out[k] = substituteBodyTemplate(v, rawQuery);
    }
    return out;
  }
  return value;
}

// ─── Generic Declarative Provider Runners ────────────────────────────────────

async function runJsonProvider(
  provider: ProviderDefinition,
  rawQuery: string,
  trackers: string[]
): Promise<TorrentResult[]> {
  const encodedQuery = encodeProviderQuery(provider, rawQuery);
  const url = (provider.urlTemplate || '').replace(/\{\{query\}\}/g, encodedQuery);
  const method = provider.method || 'GET';
  const body =
    method === 'POST' && provider.bodyTemplate
      ? JSON.stringify(substituteBodyTemplate(provider.bodyTemplate, rawQuery.trim()))
      : undefined;

  let data: unknown;
  try {
    data = await fetchJson<unknown>(url, { method, body }, PROVIDER_TIMEOUT_MS);
  } catch (err) {
    const msg = err instanceof Error ? err.message : '';
    const isTimeout = msg.includes('abort') || msg.includes('Timeout') || msg.includes('timed out');
    if (isTimeout && provider.retryOnTimeoutMs && provider.retryOnTimeoutMs > 0) {
      data = await fetchJson<unknown>(url, { method, body }, provider.retryOnTimeoutMs);
    } else {
      throw err;
    }
  }

  const fields = provider.jsonFields;
  if (!fields) return [];
  const prefix = provider.idPrefix || provider.name.toLowerCase();
  const results: TorrentResult[] = [];

  if (provider.rootKind === 'objectMap') {
    if (!data || Array.isArray(data) || typeof data !== 'object') return [];
    for (const [entryKey, rawVal] of Object.entries(data as Record<string, unknown>)) {
      if (!rawVal || typeof rawVal !== 'object') continue;
      const item = rawVal as Record<string, unknown>;
      const childrenRaw = provider.expandArray ? getByPath(item, provider.expandArray) : [item];
      if (!Array.isArray(childrenRaw)) continue;

      for (const rawChild of childrenRaw) {
        if (!rawChild || typeof rawChild !== 'object') continue;
        const child = rawChild as Record<string, unknown>;
        const magnet = asString(resolveField(item, child, fields.magnet)).trim();
        const infoHash = asString(resolveField(item, child, fields.infoHash)).trim();
        if (!magnet && !infoHash) continue;

        const vars = { key: entryKey };
        const id = fields.idTemplate
          ? renderTemplate(fields.idTemplate, vars, item, child)
          : `${prefix}-${entryKey}`;
        const title = fields.titleTemplate
          ? renderTemplate(fields.titleTemplate, vars, item, child)
          : asString(resolveField(item, child, fields.title)).trim() || entryKey;

        let bytes = parseNumberSafe(resolveField(item, child, fields.sizeBytes));
        if (bytes <= 0 && fields.sizeBytesRegexFromMagnet && magnet) {
          const m = magnet.match(new RegExp(fields.sizeBytesRegexFromMagnet, 'i'));
          if (m && m[1]) bytes = Number(m[1]) || 0;
        }

        let desc: string | undefined;
        if (fields.descTemplate) {
          const reqField = fields.descRequiredField
            ? asString(resolveField(item, child, fields.descRequiredField)).trim()
            : 'ok';
          if (reqField) {
            desc = renderTemplate(fields.descTemplate, vars, item, child);
          }
        } else if (fields.desc) {
          desc = asString(resolveField(item, child, fields.desc)).trim() || undefined;
        }

        results.push({
          id,
          title,
          provider: provider.name,
          size: humanizeSize(bytes),
          sizeBytes: bytes,
          seeds: parseIntSafe(resolveField(item, child, fields.seeds)),
          peers: parseIntSafe(resolveField(item, child, fields.peers)),
          time: formatTimeValue(resolveField(item, child, fields.time), fields.timeFormat),
          magnet: magnet || buildMagnet(infoHash, title, trackers),
          desc,
        });
      }
    }
    return results;
  }

  const arr = getByPath(data, provider.itemsPath);
  if (!Array.isArray(arr)) return [];

  arr.forEach((rawItem, idx) => {
    if (!rawItem || typeof rawItem !== 'object') return;
    const item = rawItem as Record<string, unknown>;

    if (provider.skipWhen) {
      for (const rule of provider.skipWhen) {
        if (asString(getByPath(item, rule.field)) === rule.equals) return;
      }
    }

    const childrenRaw: Array<Record<string, unknown> | null> = provider.expandArray
      ? (() => {
          const nested = getByPath(item, provider.expandArray);
          return Array.isArray(nested)
            ? nested.filter((c): c is Record<string, unknown> => !!c && typeof c === 'object')
            : [];
        })()
      : [null];

    childrenRaw.forEach((child, childIdx) => {
      const rawId = asString(resolveField(item, child, fields.id)).trim();
      const idVal = rawId || String(idx + 1);
      const vars = { id: idVal };

      const rawTitle = fields.titleTemplate
        ? renderTemplate(fields.titleTemplate, vars, item, child).trim()
        : asString(resolveField(item, child, fields.title)).trim() || rawId;
      const rawMagnet = asString(resolveField(item, child, fields.magnet)).trim();
      const rawHash = asString(resolveField(item, child, fields.infoHash)).trim();

      if (!rawTitle || (!rawMagnet && !rawHash)) return;

      const bytes = parseNumberSafe(resolveField(item, child, fields.sizeBytes));
      const shortHash = rawHash ? rawHash.slice(0, 8) : '';
      const id =
        fields.idTemplate
          ? renderTemplate(fields.idTemplate, vars, item, child)
          : provider.name === 'TorrentsCSV'
            ? `${prefix}-${idVal}-${shortHash}`
            : child
              ? `${prefix}-${idVal}-${childIdx + 1}`
              : `${prefix}-${idVal}`;

      let desc: string | undefined;
      if (fields.descTemplate && idVal) {
        desc = renderTemplate(fields.descTemplate, vars, item, child);
      } else if (fields.desc) {
        desc = asString(resolveField(item, child, fields.desc)).trim() || undefined;
      }

      results.push({
        id,
        title: rawTitle,
        provider: provider.name,
        size: humanizeSize(bytes),
        sizeBytes: bytes,
        seeds: parseIntSafe(resolveField(item, child, fields.seeds)),
        peers: parseIntSafe(resolveField(item, child, fields.peers)),
        time: formatTimeValue(resolveField(item, child, fields.time), fields.timeFormat),
        magnet: rawMagnet || buildMagnet(rawHash, rawTitle, trackers),
        desc,
      });
    });
  });

  return results;
}

function extractHtmlField(
  $: cheerio.CheerioAPI,
  row: cheerio.Cheerio<AnyNode>,
  rule: HtmlFieldRule | undefined,
  baseUrl: string
): string {
  if (!rule || !rule.selector) return '';
  let matches = row.find(rule.selector);
  if (matches.length === 0) return '';

  if (typeof rule.eq === 'number') {
    matches = rule.eq < 0 ? matches.eq(matches.length + rule.eq) : matches.eq(rule.eq);
  } else {
    matches = matches.first();
  }

  let val = '';
  if (rule.attr) {
    val = (matches.attr(rule.attr) || '').trim();
  } else if (rule.removeSelector) {
    const cloned = matches.clone();
    cloned.find(rule.removeSelector).remove();
    val = cloned.text().trim();
  } else {
    val = matches.text().trim();
  }

  if (!val) return '';

  if (rule.regex) {
    const m = val.match(new RegExp(rule.regex, 'i'));
    val = m ? (m[rule.regexGroup ?? 1] || '') : '';
  }

  if (rule.splitBefore && val) {
    val = val.split(rule.splitBefore)[0]?.trim() || val;
  }

  if (typeof rule.slice === 'number' && rule.slice > 0 && val.length > rule.slice) {
    val = val.slice(0, rule.slice);
  }

  if (rule.resolveUrl && val && !/^https?:\/\//i.test(val)) {
    val = `${baseUrl}${val.startsWith('/') ? '' : '/'}${val}`;
  }

  return val;
}

async function runHtmlProvider(
  provider: ProviderDefinition,
  rawQuery: string,
  trackers: string[]
): Promise<TorrentResult[]> {
  const mirrors = provider.mirrors?.length ? provider.mirrors : [provider.baseUrl];
  const encodedQuery = encodeProviderQuery(provider, rawQuery);
  const path = (provider.pathTemplate || '').replace(/\{\{query\}\}/g, encodedQuery);

  let html = '';
  let activeBaseUrl = mirrors[0];
  let lastError: unknown = null;

  for (const baseUrl of mirrors) {
    try {
      html = await fetchText(`${baseUrl}${path}`, PROVIDER_TIMEOUT_MS);
      activeBaseUrl = baseUrl;
      lastError = null;
      break;
    } catch (err) {
      lastError = err;
    }
  }

  if (lastError) {
    throw lastError;
  }

  const fields = provider.htmlFields;
  if (!fields || !provider.rowSelector) return [];

  const $ = cheerio.load(html);
  const prefix = provider.idPrefix || provider.name.toLowerCase();
  const skipRows = provider.skipRows ?? 0;
  const results: TorrentResult[] = [];

  $(provider.rowSelector).each((idx, el) => {
    if (idx < skipRows) return;
    const row = $(el);

    const title = extractHtmlField($, row, fields.title, activeBaseUrl);
    if (!title) return;

    const desc = extractHtmlField($, row, fields.desc, activeBaseUrl) || undefined;
    if (provider.supportsDirectMagnet === false && !desc) return;

    const link = extractHtmlField($, row, fields.link, activeBaseUrl) || undefined;
    const directMagnet = extractHtmlField($, row, fields.magnet, activeBaseUrl) || undefined;
    const infoHash = extractHtmlField($, row, fields.infoHash, activeBaseUrl);
    const magnet = directMagnet || (infoHash ? buildMagnet(infoHash, title, trackers) : undefined);

    const size = extractHtmlField($, row, fields.size, activeBaseUrl) || 'N/A';
    const time = extractHtmlField($, row, fields.time, activeBaseUrl);
    const seeds = parseIntSafe(extractHtmlField($, row, fields.seeds, activeBaseUrl));
    const peers = parseIntSafe(extractHtmlField($, row, fields.peers, activeBaseUrl));

    results.push({
      id: `${prefix}-${idx}-${title.slice(0, 12)}`,
      title,
      provider: provider.name,
      size,
      sizeBytes: parseSizeToBytes(size),
      seeds,
      peers,
      time,
      magnet,
      link,
      desc,
    });
  });

  return results;
}

// ─── Unified Search & Magnet Resolution ──────────────────────────────────────

export async function searchAllProviders(query: string): Promise<{
  results: TorrentResult[];
  totalRawHits: number;
  providerStats: ProviderStat[];
}> {
  const config = await getActiveProvidersConfig();

  const queryProviders = config.providers.filter((p) => p.type !== 'stremio');
  const tasks = queryProviders.map(
    async (provider): Promise<{ stat: ProviderStat; items: TorrentResult[] }> => {
      const start = Date.now();
      try {
        const items =
          provider.type === 'json'
            ? await runJsonProvider(provider, query, config.defaultTrackers)
            : await runHtmlProvider(provider, query, config.defaultTrackers);
        const durationMs = Date.now() - start;
        return {
          stat: {
            name: provider.name,
            status: items.length > 0 ? 'ok' : 'empty',
            count: items.length,
            durationMs,
          },
          items,
        };
      } catch (err) {
        const durationMs = Date.now() - start;
        const message = err instanceof Error ? err.message : 'Unavailable';
        const isTimeout =
          message.includes('abort') ||
          message.includes('Timeout') ||
          message.includes('timed out');
        return {
          stat: {
            name: provider.name,
            status: isTimeout ? 'timeout' : 'error',
            count: 0,
            durationMs,
            error: isTimeout ? 'Timed out' : message,
          },
          items: [],
        };
      }
    }
  );

  const settled = await Promise.all(tasks);
  const providerStats = settled.map((s) => s.stat);
  const rawResults = settled.flatMap((s) => s.items);
  const sorted = [...rawResults].sort((a, b) => b.seeds - a.seeds);

  return {
    results: sorted,
    totalRawHits: rawResults.length,
    providerStats,
  };
}

export async function searchStremioProvidersByImdb(
  movieImdbId?: string | null,
  seriesImdbId?: string | null
): Promise<Array<{ stat: ProviderStat; items: TorrentResult[] }>> {
  const config = await getActiveProvidersConfig();
  const stremioProviders = config.providers.filter((p) => p.type === 'stremio');
  if (stremioProviders.length === 0) return [];

  const validMovieId = movieImdbId && /^tt\d+/i.test(movieImdbId) ? movieImdbId : null;
  const validSeriesId = seriesImdbId && /^tt\d+/i.test(seriesImdbId) ? seriesImdbId : null;
  if (!validMovieId && !validSeriesId) return [];

  const settled = await Promise.all(
    stremioProviders.map(async (provider): Promise<{ stat: ProviderStat; items: TorrentResult[] } | null> => {
      const endpoints: string[] = [];
      if (validMovieId && provider.movieUrlTemplate) {
        endpoints.push(provider.movieUrlTemplate.replace(/\{\{imdbId\}\}/g, encodeURIComponent(validMovieId)));
      }
      if (validSeriesId && provider.seriesUrlTemplate) {
        endpoints.push(provider.seriesUrlTemplate.replace(/\{\{imdbId\}\}/g, encodeURIComponent(validSeriesId)));
      }
      if (endpoints.length === 0) return null;

      const prefix = provider.idPrefix || provider.name.toLowerCase();
      const start = Date.now();
      try {
        const responses = await Promise.all(
          endpoints.map(async (url) => {
            try {
              return await fetchJson<{ streams?: Array<Record<string, unknown>> }>(url, {}, PROVIDER_TIMEOUT_MS);
            } catch {
              return { streams: [] };
            }
          })
        );

        const seen = new Set<string>();
        const items: TorrentResult[] = [];
        for (const resp of responses) {
          for (const stream of resp.streams || []) {
            const hash = asString(stream.infoHash).trim();
            if (!/^[A-Fa-f0-9]{40}$/.test(hash) || seen.has(hash.toLowerCase())) continue;
            seen.add(hash.toLowerCase());

            const rawTitle = asString(stream.title);
            const firstLine = rawTitle.split('\n').map((l) => l.trim()).find(Boolean) || '';
            const hints = stream.behaviorHints as Record<string, unknown> | undefined;
            const title = firstLine || asString(hints?.filename).trim();
            if (!title) continue;

            const seedMatch = rawTitle.match(/👤\s*(\d+)/);
            const seeds = seedMatch ? parseIntSafe(seedMatch[1]) : 0;

            const sizeMatch = rawTitle.match(/💾\s*([\d.,]+\s*(?:TB|GB|MB|KB|TiB|GiB|MiB|KiB|B))/i);
            const sizeBytes = sizeMatch ? parseSizeToBytes(sizeMatch[1]) : 0;
            const size = sizeBytes > 0 ? humanizeSize(sizeBytes) : 'N/A';

            const trackers = [...config.defaultTrackers];
            if (Array.isArray(stream.sources)) {
              for (const src of stream.sources) {
                if (typeof src === 'string' && src.startsWith('tracker:')) {
                  const tr = src.slice('tracker:'.length).trim();
                  if (tr && !trackers.includes(tr)) trackers.push(tr);
                }
              }
            }

            items.push({
              id: `${prefix}-${hash.slice(0, 12).toLowerCase()}`,
              title,
              provider: provider.name,
              size,
              sizeBytes,
              seeds,
              peers: 0,
              time: '',
              magnet: buildMagnet(hash, title, trackers),
            });
            if (items.length >= 35) break;
          }
        }

        return {
          stat: {
            name: provider.name,
            status: items.length > 0 ? 'ok' : 'empty',
            count: items.length,
            durationMs: Date.now() - start,
          },
          items,
        };
      } catch (err) {
        return {
          stat: {
            name: provider.name,
            status: 'error',
            count: 0,
            durationMs: Date.now() - start,
            error: err instanceof Error ? err.message : 'Unavailable',
          },
          items: [],
        };
      }
    })
  );

  return settled.filter((e): e is { stat: ProviderStat; items: TorrentResult[] } => e !== null);
}

export async function resolveMagnetLink(descUrl: string, title = ''): Promise<string> {
  const config = await getActiveProvidersConfig();
  const allowedHosts = new Set(config.allowedMagnetHosts.map((h) => h.toLowerCase()));

  let parsed: URL;
  try {
    parsed = new URL(descUrl);
  } catch {
    throw new Error('Invalid torrent detail URL');
  }

  if (!['http:', 'https:'].includes(parsed.protocol)) {
    throw new Error('Unsupported protocol');
  }

  if (!allowedHosts.has(parsed.hostname.toLowerCase())) {
    throw new Error(`Host "${parsed.hostname}" is not an allowlisted torrent provider`);
  }

  const html = await fetchText(parsed.toString(), 5000);
  const $ = cheerio.load(html);

  const directMagnet = $(config.magnetResolver.directMagnetSelector).first().attr('href');
  if (directMagnet) return directMagnet;

  if (config.magnetResolver.infoHashSelector) {
    const hashText = $(config.magnetResolver.infoHashSelector).first().text().trim();
    if (/^[A-Fa-f0-9]{40}$/.test(hashText)) {
      return buildMagnet(hashText, title || 'MyTorrent', config.defaultTrackers);
    }
  }

  const rawMatch = html.match(new RegExp(config.magnetResolver.rawMagnetRegex, 'i'));
  if (rawMatch) return rawMatch[0];

  throw new Error('Could not locate magnet link on provider page');
}
