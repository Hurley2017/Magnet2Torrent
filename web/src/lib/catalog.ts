import rawProvidersConfig from '../../public/providers.json';

export interface TorrentResult {
  id: string;
  title: string;
  provider: string;
  size: string;
  sizeBytes: number;
  seeds: number;
  peers: number;
  time: string;
  magnet?: string;
  desc?: string;
  link?: string;
  isExactMatch?: boolean;
}

export interface ProviderInfo {
  name: string;
  description: string;
  baseUrl: string;
  supportsDirectMagnet: boolean;
}

export interface ProviderStat {
  name: string;
  status: 'ok' | 'empty' | 'error' | 'timeout';
  count: number;
  durationMs: number;
  error?: string;
}

export interface MediaMetadata {
  type: 'movie' | 'series';
  name: string;
  poster?: string;
  rating?: string;
  year?: string;
  runtime?: string;
  genres: string[];
  director?: string[];
  cast?: string[];
  description?: string;
  country?: string;
  awards?: string;
  episodesCount?: number;
  seasonsCount?: number;
  imdbId?: string;
}

export interface SearchResponse {
  query: string;
  totalRawHits: number;
  results: TorrentResult[];
  providerStats: ProviderStat[];
  media: MediaMetadata | null;
  durationMs: number;
}

export interface HtmlFieldRule {
  selector: string;
  attr?: string;
  eq?: number;
  removeSelector?: string;
  resolveUrl?: boolean;
  regex?: string;
  regexGroup?: number;
  splitBefore?: string;
  slice?: number;
}

export interface JsonSkipRule {
  field: string;
  equals: string;
}

export interface JsonFieldMap {
  id?: string;
  idTemplate?: string;
  title?: string;
  titleTemplate?: string;
  magnet?: string;
  infoHash?: string;
  sizeBytes?: string;
  sizeBytesRegexFromMagnet?: string;
  seeds?: string;
  peers?: string;
  time?: string;
  timeFormat?: 'unix' | 'isoDatePrefix' | 'dateParse' | 'raw';
  desc?: string;
  descRequiredField?: string;
  descTemplate?: string;
}

export interface ProviderDefinition {
  name: string;
  description: string;
  baseUrl: string;
  supportsDirectMagnet: boolean;
  type: 'json' | 'html' | 'stremio';
  idPrefix?: string;
  hasUnknownSeeds?: boolean;
  queryMode?: 'default' | 'slug';
  queryTransform?: string;
  method?: 'GET' | 'POST';
  urlTemplate?: string;
  movieUrlTemplate?: string;
  seriesUrlTemplate?: string;
  bodyTemplate?: Record<string, unknown>;
  retryOnTimeoutMs?: number;
  rootKind?: 'array' | 'objectMap';
  itemsPath?: string;
  expandArray?: string;
  skipWhen?: JsonSkipRule[];
  jsonFields?: JsonFieldMap;
  mirrors?: string[];
  pathTemplate?: string;
  rowSelector?: string;
  skipRows?: number;
  htmlFields?: {
    title?: HtmlFieldRule;
    desc?: HtmlFieldRule;
    link?: HtmlFieldRule;
    magnet?: HtmlFieldRule;
    infoHash?: HtmlFieldRule;
    seeds?: HtmlFieldRule;
    peers?: HtmlFieldRule;
    time?: HtmlFieldRule;
    size?: HtmlFieldRule;
  };
}

export interface MagnetResolverConfig {
  directMagnetSelector: string;
  infoHashSelector: string;
  rawMagnetRegex: string;
}

export interface ProvidersConfig {
  schemaVersion: number;
  version: string;
  updatedAt?: string;
  releaseNotes?: string;
  defaultRemoteUrl?: string;
  fallbackRemoteUrl?: string;
  defaultTrackers: string[];
  extraPublicTrackers?: string[];
  allowedMagnetHosts: string[];
  magnetResolver: MagnetResolverConfig;
  providers: ProviderDefinition[];
}

export const BUNDLED_PROVIDERS_CONFIG: ProvidersConfig =
  rawProvidersConfig as unknown as ProvidersConfig;

export const PROVIDERS: ProviderInfo[] = BUNDLED_PROVIDERS_CONFIG.providers.map((p) => ({
  name: p.name,
  description: p.description,
  baseUrl: p.baseUrl,
  supportsDirectMagnet: p.supportsDirectMagnet,
}));
