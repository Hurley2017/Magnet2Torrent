using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using MyTorrent.Models;

namespace MyTorrent.Services;

/// <summary>
/// Cross-platform torrent search & metadata dossier service driven dynamically
/// by ProviderConfigManager (shared providers.json) using AngleSharp CSS selectors
/// and generic JSON extraction, with progressive streaming and bounded TTL caching.
/// </summary>
public sealed partial class SearchService
{
    private static readonly HttpClient DefaultHttp = CreateHttpClient();
    private static readonly IBrowsingContext HtmlContext = BrowsingContext.New(Configuration.Default);

    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromMilliseconds(6000);
    private static readonly TimeSpan MediaTimeout = TimeSpan.FromMilliseconds(2600);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private const int MaxCacheEntries = 25;

    private static readonly Lazy<ProvidersConfig> StaticDefaultConfig = new(() =>
    {
        var json = ProviderConfigManager.ReadEmbeddedProvidersJson();
        if (ProviderConfigManager.TryValidateConfigJson(json, allowLoopbackForTesting: false, out var cfg, out _) && cfg != null)
            return cfg;
        return new ProvidersConfig();
    });

    public static string[] DefaultTrackers => StaticDefaultConfig.Value.DefaultTrackers.ToArray();

    public static string[] AllPublicTrackers =>
        StaticDefaultConfig.Value.DefaultTrackers
            .Concat(StaticDefaultConfig.Value.ExtraPublicTrackers)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private readonly ProviderConfigManager? _configManager;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (SearchResponse Response, DateTimeOffset ExpiresAt)> _searchCache =
        new(StringComparer.OrdinalIgnoreCase);

    public SearchService(ProviderConfigManager? configManager = null, HttpClient? httpClient = null)
    {
        _configManager = configManager;
        _http = httpClient ?? DefaultHttp;
        if (_configManager != null)
        {
            _configManager.ConfigReloaded += (_, _) => ClearCache();
        }
    }

    public ProvidersConfig CurrentConfig => _configManager?.ActiveConfig ?? StaticDefaultConfig.Value;

    public IReadOnlyList<ProviderInfo> Providers =>
        CurrentConfig.Providers.Select(p => new ProviderInfo
        {
            Name = p.Name,
            Description = p.Description,
            BaseUrl = p.BaseUrl,
            SupportsDirectMagnet = p.SupportsDirectMagnet
        }).ToList();

    public IReadOnlyList<string> GetAllActivePublicTrackers()
    {
        var cfg = CurrentConfig;
        return cfg.DefaultTrackers
            .Concat(cfg.ExtraPublicTrackers)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void ClearCache() => _searchCache.Clear();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromMilliseconds(3500),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var client = new HttpClient(handler);
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        return client;
    }

    public static string BuildMagnet(string infoHash, string title, IReadOnlyList<string>? trackers = null)
    {
        var clean = (infoHash ?? string.Empty).Trim();
        var activeTrackers = trackers is { Count: > 0 } ? trackers : DefaultTrackers;
        var tr = string.Join("&", activeTrackers.Select(t => $"tr={Uri.EscapeDataString(t)}"));
        var dn = Uri.EscapeDataString(string.IsNullOrWhiteSpace(title) ? "MyTorrent" : title);
        return $"magnet:?xt=urn:btih:{clean}&dn={dn}&{tr}";
    }

    public static string HumanizeSize(long bytes)
    {
        if (bytes <= 0) return "N/A";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double val = bytes;
        var u = 0;
        while (val >= 1024 && u < units.Length - 1)
        {
            val /= 1024;
            u++;
        }
        return $"{val.ToString(u >= 2 ? "0.00" : "0.0", CultureInfo.InvariantCulture)} {units[u]}";
    }

    public static long ParseSizeToBytes(string? sizeStr)
    {
        if (string.IsNullOrWhiteSpace(sizeStr)) return 0;
        var m = SizeRegex().Match(sizeStr.Trim());
        if (!m.Success) return 0;
        if (!double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
            return 0;

        var unit = m.Groups[2].Value.ToLowerInvariant();
        double mult = unit switch
        {
            "kb" or "kib" => 1024d,
            "mb" or "mib" => 1024d * 1024,
            "gb" or "gib" => 1024d * 1024 * 1024,
            "tb" or "tib" => 1024d * 1024 * 1024 * 1024,
            _ => 1d
        };
        return (long)Math.Round(num * mult);
    }

    private static int ParseIntSafe(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var digits = raw.Replace(",", "").Trim();
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Max(0, n) : 0;
    }

    private static long ParseLongSafe(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var cleaned = raw.Replace(",", "").Trim();
        if (long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return Math.Max(0, l);
        if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return Math.Max(0, (long)Math.Round(d));
        return 0;
    }

    private static string FormatEpoch(long epochSec)
    {
        if (epochSec <= 0) return string.Empty;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(epochSec).UtcDateTime.ToString("yyyy-MM-dd");
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FormatTimeValue(string? raw, string? format)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        if (string.Equals(format, "unix", StringComparison.OrdinalIgnoreCase))
            return FormatEpoch(ParseLongSafe(raw));
        var trimmed = raw.Trim();
        if (string.Equals(format, "isoDatePrefix", StringComparison.OrdinalIgnoreCase))
            return trimmed.Length >= 10 ? trimmed[..10] : trimmed;
        if (string.Equals(format, "dateParse", StringComparison.OrdinalIgnoreCase))
            return DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
                ? dt.UtcDateTime.ToString("yyyy-MM-dd")
                : string.Empty;
        return trimmed;
    }

    private async Task<string> FetchTextAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/json,application/xhtml+xml;q=0.9,*/*;q=0.8");
        using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    private async Task<JsonDocument> FetchJsonAsync(string url, string? postJson, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(postJson != null ? HttpMethod.Post : HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (postJson != null)
            req.Content = new StringContent(postJson, Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
    }

    // ─── Generic Declarative Provider Execution (JSON + AngleSharp HTML) ─────

    private static string EncodeProviderQuery(ProviderDefinition provider, string rawQuery)
    {
        var effective = rawQuery.Trim();
        if (!string.IsNullOrEmpty(provider.QueryTransform))
            effective = provider.QueryTransform.Replace("{{rawQuery}}", effective, StringComparison.Ordinal);
        if (string.Equals(provider.QueryMode, "slug", StringComparison.OrdinalIgnoreCase))
            effective = MultiSpaceRegex().Replace(effective, "-");
        return Uri.EscapeDataString(effective);
    }

    private static string? BuildPostBody(JsonElement? template, string rawQuery)
    {
        if (template == null || template.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return null;

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            WriteSubstitutedJson(writer, template.Value, rawQuery);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteSubstitutedJson(Utf8JsonWriter writer, JsonElement el, string rawQuery)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in el.EnumerateObject())
                {
                    writer.WritePropertyName(prop.Name);
                    WriteSubstitutedJson(writer, prop.Value, rawQuery);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in el.EnumerateArray())
                    WriteSubstitutedJson(writer, item, rawQuery);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                var s = el.GetString() ?? string.Empty;
                writer.WriteStringValue(s.Replace("{{rawQuery}}", rawQuery, StringComparison.Ordinal));
                break;
            default:
                el.WriteTo(writer);
                break;
        }
    }

    private static bool TryGetByPath(JsonElement root, string? path, out JsonElement value)
    {
        value = root;
        if (string.IsNullOrWhiteSpace(path)) return true;
        foreach (var seg in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(seg, out value))
                return false;
        }
        return true;
    }

    private static string GetFieldString(JsonElement item, JsonElement? child, string? expr)
    {
        if (string.IsNullOrWhiteSpace(expr)) return string.Empty;
        JsonElement target;
        if (expr.StartsWith("child.", StringComparison.Ordinal))
        {
            if (child == null || !TryGetByPath(child.Value, expr["child.".Length..], out target))
                return string.Empty;
        }
        else if (!TryGetByPath(item, expr, out target))
        {
            return string.Empty;
        }

        return ElementToString(target);
    }

    private static string ElementToString(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? string.Empty,
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array when v.GetArrayLength() > 0 && v[0].ValueKind == JsonValueKind.String => v[0].GetString() ?? string.Empty,
        _ => string.Empty
    };

    private static string RenderTemplate(
        string template,
        Dictionary<string, string> vars,
        JsonElement item,
        JsonElement? child)
    {
        return TemplateTokenRegex().Replace(template, m =>
        {
            var token = m.Groups[1].Value.Trim();
            if (vars.TryGetValue(token, out var v)) return v;
            return GetFieldString(item, child, token);
        });
    }

    private async Task<List<TorrentResult>> RunJsonProviderAsync(
        ProviderDefinition provider,
        string rawQuery,
        IReadOnlyList<string> trackers,
        CancellationToken ct)
    {
        var encoded = EncodeProviderQuery(provider, rawQuery);
        var url = (provider.UrlTemplate ?? string.Empty).Replace("{{query}}", encoded, StringComparison.Ordinal);
        var isPost = string.Equals(provider.Method, "POST", StringComparison.OrdinalIgnoreCase);
        var postBody = isPost ? BuildPostBody(provider.BodyTemplate, rawQuery.Trim()) : null;

        JsonDocument doc;
        try
        {
            doc = await FetchJsonAsync(url, postBody, ProviderTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            provider.RetryOnTimeoutMs is > 0 &&
            (ex is OperationCanceledException or TaskCanceledException or TimeoutException))
        {
            doc = await FetchJsonAsync(url, postBody, TimeSpan.FromMilliseconds(provider.RetryOnTimeoutMs.Value), ct).ConfigureAwait(false);
        }

        using var owned = doc;
        return ParseJsonProviderDocument(provider, owned.RootElement, trackers);
    }

    public static List<TorrentResult> ParseJsonProviderDocument(
        ProviderDefinition provider,
        JsonElement root,
        IReadOnlyList<string>? trackers = null)
    {
        var fields = provider.JsonFields;
        if (fields == null) return [];
        var activeTrackers = trackers is { Count: > 0 } ? trackers : DefaultTrackers;
        var prefix = !string.IsNullOrWhiteSpace(provider.IdPrefix) ? provider.IdPrefix! : provider.Name.ToLowerInvariant();
        var list = new List<TorrentResult>();

        if (string.Equals(provider.RootKind, "objectMap", StringComparison.OrdinalIgnoreCase))
        {
            if (root.ValueKind != JsonValueKind.Object) return list;
            foreach (var prop in root.EnumerateObject())
            {
                var item = prop.Value;
                if (item.ValueKind != JsonValueKind.Object) continue;

                IEnumerable<JsonElement> children;
                if (!string.IsNullOrWhiteSpace(provider.ExpandArray))
                {
                    if (!TryGetByPath(item, provider.ExpandArray, out var arr) || arr.ValueKind != JsonValueKind.Array)
                        continue;
                    children = arr.EnumerateArray();
                }
                else
                {
                    children = [item];
                }

                foreach (var child in children)
                {
                    if (child.ValueKind != JsonValueKind.Object) continue;
                    var magnet = GetFieldString(item, child, fields.Magnet).Trim();
                    var hash = GetFieldString(item, child, fields.InfoHash).Trim();
                    if (string.IsNullOrWhiteSpace(magnet) && string.IsNullOrWhiteSpace(hash)) continue;

                    var vars = new Dictionary<string, string>(StringComparer.Ordinal) { ["key"] = prop.Name };
                    var id = !string.IsNullOrWhiteSpace(fields.IdTemplate)
                        ? RenderTemplate(fields.IdTemplate!, vars, item, child)
                        : $"{prefix}-{prop.Name}";
                    var title = !string.IsNullOrWhiteSpace(fields.TitleTemplate)
                        ? RenderTemplate(fields.TitleTemplate!, vars, item, child)
                        : GetFieldString(item, child, fields.Title).Trim();
                    if (string.IsNullOrWhiteSpace(title)) title = prop.Name;

                    var bytes = ParseLongSafe(GetFieldString(item, child, fields.SizeBytes));
                    if (bytes <= 0 && !string.IsNullOrWhiteSpace(fields.SizeBytesRegexFromMagnet) && !string.IsNullOrWhiteSpace(magnet))
                    {
                        var m = Regex.Match(magnet, fields.SizeBytesRegexFromMagnet, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
                        if (m.Success && m.Groups.Count > 1 && long.TryParse(m.Groups[1].Value, out var xl))
                            bytes = xl;
                    }

                    string? desc = null;
                    if (!string.IsNullOrWhiteSpace(fields.DescTemplate))
                    {
                        var reqVal = !string.IsNullOrWhiteSpace(fields.DescRequiredField)
                            ? GetFieldString(item, child, fields.DescRequiredField).Trim()
                            : "ok";
                        if (!string.IsNullOrWhiteSpace(reqVal))
                            desc = RenderTemplate(fields.DescTemplate!, vars, item, child);
                    }
                    else if (!string.IsNullOrWhiteSpace(fields.Desc))
                    {
                        desc = NullIfEmpty(GetFieldString(item, child, fields.Desc).Trim());
                    }

                    list.Add(new TorrentResult
                    {
                        Id = id,
                        Title = title,
                        Provider = provider.Name,
                        Size = HumanizeSize(bytes),
                        SizeBytes = bytes,
                        Seeds = ParseIntSafe(GetFieldString(item, child, fields.Seeds)),
                        Peers = ParseIntSafe(GetFieldString(item, child, fields.Peers)),
                        HasUnknownSeeds = provider.HasUnknownSeeds,
                        Time = FormatTimeValue(GetFieldString(item, child, fields.Time), fields.TimeFormat),
                        Magnet = !string.IsNullOrWhiteSpace(magnet) ? magnet : BuildMagnet(hash, title, activeTrackers),
                        Desc = desc
                    });
                }
            }
            return list;
        }

        if (!TryGetByPath(root, provider.ItemsPath, out var arrayEl) || arrayEl.ValueKind != JsonValueKind.Array)
            return list;

        var idx = 0;
        foreach (var item in arrayEl.EnumerateArray())
        {
            idx++;
            if (item.ValueKind != JsonValueKind.Object) continue;

            if (provider.SkipWhen is { Count: > 0 })
            {
                var shouldSkip = false;
                foreach (var rule in provider.SkipWhen)
                {
                    if (string.Equals(GetFieldString(item, null, rule.Field), rule.EqualsValue, StringComparison.Ordinal))
                    {
                        shouldSkip = true;
                        break;
                    }
                }
                if (shouldSkip) continue;
            }

            IEnumerable<JsonElement?> children;
            if (!string.IsNullOrWhiteSpace(provider.ExpandArray))
            {
                if (!TryGetByPath(item, provider.ExpandArray, out var childArr) || childArr.ValueKind != JsonValueKind.Array)
                    continue;
                children = childArr.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object).Select(c => (JsonElement?)c);
            }
            else
            {
                children = [null];
            }

            var childIdx = 0;
            foreach (var child in children)
            {
                childIdx++;
                var rawId = GetFieldString(item, child, fields.Id).Trim();
                var idVal = string.IsNullOrWhiteSpace(rawId) ? idx.ToString(CultureInfo.InvariantCulture) : rawId;
                var vars = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = idVal };

                var rawTitle = !string.IsNullOrWhiteSpace(fields.TitleTemplate)
                    ? RenderTemplate(fields.TitleTemplate!, vars, item, child).Trim()
                    : GetFieldString(item, child, fields.Title).Trim();
                if (string.IsNullOrWhiteSpace(rawTitle)) rawTitle = rawId;

                var rawMagnet = GetFieldString(item, child, fields.Magnet).Trim();
                var rawHash = GetFieldString(item, child, fields.InfoHash).Trim();

                if (string.IsNullOrWhiteSpace(rawTitle) || (string.IsNullOrWhiteSpace(rawMagnet) && string.IsNullOrWhiteSpace(rawHash)))
                    continue;

                var bytes = ParseLongSafe(GetFieldString(item, child, fields.SizeBytes));
                var shortHash = rawHash.Length >= 8 ? rawHash[..8] : rawHash;

                var id = !string.IsNullOrWhiteSpace(fields.IdTemplate)
                    ? RenderTemplate(fields.IdTemplate!, vars, item, child)
                    : string.Equals(provider.Name, "TorrentsCSV", StringComparison.OrdinalIgnoreCase)
                        ? $"{prefix}-{idVal}-{shortHash}"
                        : child != null
                            ? $"{prefix}-{idVal}-{childIdx}"
                            : $"{prefix}-{idVal}";

                string? desc = null;
                if (!string.IsNullOrWhiteSpace(fields.DescTemplate) && !string.IsNullOrWhiteSpace(idVal))
                    desc = RenderTemplate(fields.DescTemplate!, vars, item, child);
                else if (!string.IsNullOrWhiteSpace(fields.Desc))
                    desc = NullIfEmpty(GetFieldString(item, child, fields.Desc).Trim());

                list.Add(new TorrentResult
                {
                    Id = id,
                    Title = rawTitle,
                    Provider = provider.Name,
                    Size = HumanizeSize(bytes),
                    SizeBytes = bytes,
                    Seeds = ParseIntSafe(GetFieldString(item, child, fields.Seeds)),
                    Peers = ParseIntSafe(GetFieldString(item, child, fields.Peers)),
                    HasUnknownSeeds = provider.HasUnknownSeeds,
                    Time = FormatTimeValue(GetFieldString(item, child, fields.Time), fields.TimeFormat),
                    Magnet = !string.IsNullOrWhiteSpace(rawMagnet) ? rawMagnet : BuildMagnet(rawHash, rawTitle, activeTrackers),
                    Desc = desc
                });
            }
        }

        return list;
    }

    private async Task<List<TorrentResult>> RunHtmlProviderAsync(
        ProviderDefinition provider,
        string rawQuery,
        IReadOnlyList<string> trackers,
        CancellationToken ct)
    {
        var mirrors = provider.Mirrors is { Count: > 0 } ? provider.Mirrors : [provider.BaseUrl];
        var encoded = EncodeProviderQuery(provider, rawQuery);
        var path = (provider.PathTemplate ?? string.Empty).Replace("{{query}}", encoded, StringComparison.Ordinal);

        string? html = null;
        var activeBaseUrl = mirrors[0];
        Exception? lastErr = null;

        foreach (var baseUrl in mirrors)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                html = await FetchTextAsync($"{baseUrl}{path}", ProviderTimeout, ct).ConfigureAwait(false);
                activeBaseUrl = baseUrl;
                lastErr = null;
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }

        if (html == null)
            throw lastErr ?? new HttpRequestException("All provider mirrors failed.");

        return await ParseHtmlProviderDocumentAsync(provider, html, activeBaseUrl, trackers, ct).ConfigureAwait(false);
    }

    public static async Task<List<TorrentResult>> ParseHtmlProviderDocumentAsync(
        ProviderDefinition provider,
        string html,
        string activeBaseUrl,
        IReadOnlyList<string>? trackers = null,
        CancellationToken ct = default)
    {
        var fields = provider.HtmlFields;
        if (fields == null || string.IsNullOrWhiteSpace(provider.RowSelector))
            return [];

        var activeTrackers = trackers is { Count: > 0 } ? trackers : DefaultTrackers;
        var prefix = !string.IsNullOrWhiteSpace(provider.IdPrefix) ? provider.IdPrefix! : provider.Name.ToLowerInvariant();
        using var doc = await HtmlContext.OpenAsync(req => req.Content(html), ct).ConfigureAwait(false);
        var rows = doc.QuerySelectorAll(provider.RowSelector);
        if (rows.Length == 0) return [];

        var list = new List<TorrentResult>();
        for (var i = provider.SkipRows; i < rows.Length; i++)
        {
            var row = rows[i];
            var title = ExtractHtmlField(row, fields.Title, activeBaseUrl);
            if (string.IsNullOrWhiteSpace(title)) continue;

            var desc = NullIfEmpty(ExtractHtmlField(row, fields.Desc, activeBaseUrl));
            if (!provider.SupportsDirectMagnet && desc == null) continue;

            var link = NullIfEmpty(ExtractHtmlField(row, fields.Link, activeBaseUrl));
            var directMagnet = NullIfEmpty(ExtractHtmlField(row, fields.Magnet, activeBaseUrl));
            var infoHash = ExtractHtmlField(row, fields.InfoHash, activeBaseUrl);
            var magnet = directMagnet ?? (!string.IsNullOrWhiteSpace(infoHash) ? BuildMagnet(infoHash, title, activeTrackers) : null);

            var size = ExtractHtmlField(row, fields.Size, activeBaseUrl);
            if (string.IsNullOrWhiteSpace(size)) size = "N/A";
            var time = ExtractHtmlField(row, fields.Time, activeBaseUrl);
            var seeds = ParseIntSafe(ExtractHtmlField(row, fields.Seeds, activeBaseUrl));
            var peers = ParseIntSafe(ExtractHtmlField(row, fields.Peers, activeBaseUrl));
            var shortTitle = title.Length > 12 ? title[..12] : title;

            list.Add(new TorrentResult
            {
                Id = $"{prefix}-{i}-{shortTitle}",
                Title = title,
                Provider = provider.Name,
                Size = size,
                SizeBytes = ParseSizeToBytes(size),
                Seeds = seeds,
                Peers = peers,
                HasUnknownSeeds = provider.HasUnknownSeeds,
                Time = time,
                Magnet = magnet,
                Link = link,
                Desc = desc
            });
        }

        return list;
    }

    private static string ExtractHtmlField(IElement row, HtmlFieldRule? rule, string baseUrl)
    {
        if (rule == null || string.IsNullOrWhiteSpace(rule.Selector)) return string.Empty;
        var matches = row.QuerySelectorAll(rule.Selector);
        if (matches.Length == 0) return string.Empty;

        IElement selected;
        if (rule.Eq.HasValue)
        {
            var idx = rule.Eq.Value < 0 ? matches.Length + rule.Eq.Value : rule.Eq.Value;
            if (idx < 0 || idx >= matches.Length) return string.Empty;
            selected = matches[idx];
        }
        else
        {
            selected = matches[0];
        }

        string val;
        if (!string.IsNullOrWhiteSpace(rule.Attr))
        {
            val = (selected.GetAttribute(rule.Attr) ?? string.Empty).Trim();
        }
        else if (!string.IsNullOrWhiteSpace(rule.RemoveSelector))
        {
            var clone = (IElement)selected.Clone(deep: true);
            foreach (var toRemove in clone.QuerySelectorAll(rule.RemoveSelector).ToArray())
                toRemove.Remove();
            val = (clone.TextContent ?? string.Empty).Trim();
        }
        else
        {
            val = (selected.TextContent ?? string.Empty).Trim();
        }

        val = WebUtility.HtmlDecode(val);
        if (string.IsNullOrWhiteSpace(val)) return string.Empty;

        if (!string.IsNullOrWhiteSpace(rule.Regex))
        {
            var m = Regex.Match(val, rule.Regex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
            var grp = rule.RegexGroup ?? 1;
            val = m.Success && m.Groups.Count > grp ? m.Groups[grp].Value.Trim() : string.Empty;
        }

        if (!string.IsNullOrEmpty(rule.SplitBefore) && !string.IsNullOrEmpty(val))
        {
            var idx = val.IndexOf(rule.SplitBefore, StringComparison.Ordinal);
            if (idx >= 0) val = val[..idx].Trim();
        }

        if (rule.Slice is > 0 && val.Length > rule.Slice.Value)
            val = val[..rule.Slice.Value];

        if (rule.ResolveUrl && !string.IsNullOrWhiteSpace(val) &&
            !val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !val.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var cleanBase = baseUrl.TrimEnd('/');
            var cleanPath = val.StartsWith('/') ? val : "/" + val;
            val = cleanBase + cleanPath;
        }

        return val;
    }

    // ─── Media Dossier (Cinemeta + TVmaze fallback) ──────────────────────────

    private sealed class CatalogCandidate
    {
        public string Id { get; init; } = "";
        public string Type { get; init; } = "movie";
        public string Name { get; init; } = "";
        public string? Poster { get; init; }
        public string? ReleaseInfo { get; init; }
    }

    private sealed class PrefetchedMedia
    {
        public string Cleaned { get; init; } = "";
        public CatalogCandidate? Movie { get; init; }
        public CatalogCandidate? Series { get; init; }
    }

    private static string CleanMediaQuery(string rawQuery)
    {
        var s = SeasonEpCleanupRegex().Replace(rawQuery, " ");
        s = QualityCleanupRegex().Replace(s, " ");
        s = YearRegex().Replace(s, " ");
        return MultiSpaceRegex().Replace(s, " ").Trim();
    }

    private static string NormalizeTitle(string str)
    {
        var clean = NonAlphaNumRegex().Replace(str.ToLowerInvariant(), " ");
        return MultiSpaceRegex().Replace(clean, " ").Trim();
    }

    private async Task<PrefetchedMedia?> PrefetchMediaAsync(string rawQuery, CancellationToken ct)
    {
        if (NonMediaQueryRegex().IsMatch(rawQuery)) return null;
        var cleaned = CleanMediaQuery(rawQuery);
        if (string.IsNullOrWhiteSpace(cleaned)) cleaned = rawQuery.Trim();
        if (cleaned.Length < 2) return null;

        var mTask = TryFetchTopCandidateAsync($"https://v3-cinemeta.strem.io/catalog/movie/top/search={Uri.EscapeDataString(cleaned)}.json", "movie", cleaned, ct);
        var sTask = TryFetchTopCandidateAsync($"https://v3-cinemeta.strem.io/catalog/series/top/search={Uri.EscapeDataString(cleaned)}.json", "series", cleaned, ct);
        await Task.WhenAll(mTask, sTask).ConfigureAwait(false);

        return new PrefetchedMedia
        {
            Cleaned = cleaned,
            Movie = mTask.Result,
            Series = sTask.Result
        };
    }

    public static bool IsAcceptableMediaMatch(string candidateTitle, string cleanedQuery)
    {
        var normQuery = NormalizeTitle(cleanedQuery);
        var normCandidate = NormalizeTitle(candidateTitle);
        if (string.IsNullOrEmpty(normQuery) || string.IsNullOrEmpty(normCandidate))
            return false;
        if (normCandidate == normQuery)
            return true;

        var queryTokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var candTokens = new HashSet<string>(
            normCandidate.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);
        if (queryTokens.Length == 0 || candTokens.Count == 0)
            return false;

        var significant = queryTokens.Where(t => t.Length >= 2 && t != "the").ToArray();
        if (significant.Length == 0)
            significant = queryTokens;

        if (!significant.All(candTokens.Contains))
            return false;

        return candTokens.Count <= Math.Max(queryTokens.Length * 2 + 2, 6);
    }

    private async Task<CatalogCandidate?> TryFetchTopCandidateAsync(string url, string type, string fallbackName, CancellationToken ct)
    {
        try
        {
            using var doc = await FetchJsonAsync(url, null, MediaTimeout, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("metas", out var metas) || metas.ValueKind != JsonValueKind.Array || metas.GetArrayLength() == 0)
                return null;

            var normQuery = NormalizeTitle(fallbackName);
            CatalogCandidate? bestMatch = null;
            var limit = Math.Min(metas.GetArrayLength(), 6);
            for (var i = 0; i < limit; i++)
            {
                var meta = metas[i];
                var id = NullIfEmpty(GetStr(meta, "imdb_id")) ?? NullIfEmpty(GetStr(meta, "id"));
                if (id == null) continue;
                var candidateName = NullIfEmpty(GetStr(meta, "name"));
                if (candidateName == null || !IsAcceptableMediaMatch(candidateName, fallbackName))
                    continue;

                var cand = new CatalogCandidate
                {
                    Id = id,
                    Type = type,
                    Name = candidateName,
                    Poster = NullIfEmpty(GetStr(meta, "poster")),
                    ReleaseInfo = NullIfEmpty(GetStr(meta, "releaseInfo"))
                };

                if (NormalizeTitle(candidateName) == normQuery)
                    return cand;
                bestMatch ??= cand;
            }
            return bestMatch;
        }
        catch
        {
            return null;
        }
    }

    private async Task<MediaMetadata?> FetchFullCinemetaAsync(CatalogCandidate candidate, CancellationToken ct)
    {
        var url = $"https://v3-cinemeta.strem.io/meta/{candidate.Type}/{Uri.EscapeDataString(candidate.Id)}.json";
        try
        {
            using var doc = await FetchJsonAsync(url, null, MediaTimeout, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("meta", out var m) || m.ValueKind != JsonValueKind.Object)
                return null;

            var seasons = new HashSet<int>();
            int? epCount = null;
            if (m.TryGetProperty("videos", out var videos) && videos.ValueKind == JsonValueKind.Array && videos.GetArrayLength() > 0)
            {
                epCount = videos.GetArrayLength();
                foreach (var v in videos.EnumerateArray())
                {
                    if (v.TryGetProperty("season", out var sec) && sec.TryGetInt32(out var sNum) && sNum > 0)
                        seasons.Add(sNum);
                }
            }

            var genres = GetStringList(m, "genres");
            if (genres.Count == 0) genres = GetStringList(m, "genre");
            var year = NullIfEmpty(GetStr(m, "releaseInfo")) ?? NullIfEmpty(GetStr(m, "year")) ?? candidate.ReleaseInfo;

            return new MediaMetadata
            {
                Type = candidate.Type,
                Name = NullIfEmpty(GetStr(m, "name")) ?? candidate.Name,
                Poster = NullIfEmpty(GetStr(m, "poster")) ?? candidate.Poster,
                Background = NullIfEmpty(GetStr(m, "background")),
                Rating = NullIfEmpty(GetStr(m, "imdbRating")),
                Year = year,
                Runtime = NullIfEmpty(GetStr(m, "runtime")),
                Genres = genres,
                Director = NullIfEmptyList(GetStringList(m, "director").Take(3).ToList()),
                Cast = NullIfEmptyList(GetStringList(m, "cast").Take(5).ToList()),
                Description = NullIfEmpty(GetStr(m, "description")),
                Country = NullIfEmpty(GetStr(m, "country")),
                Awards = NullIfEmpty(GetStr(m, "awards")),
                EpisodesCount = epCount,
                SeasonsCount = seasons.Count > 0 ? seasons.Count : null,
                ImdbId = NullIfEmpty(GetStr(m, "imdb_id")) ?? candidate.Id,
                Episodes = ParseCinemetaEpisodes(m)
            };
        }
        catch
        {
            return new MediaMetadata
            {
                Type = candidate.Type,
                Name = candidate.Name,
                Poster = candidate.Poster,
                Year = candidate.ReleaseInfo,
                ImdbId = candidate.Id
            };
        }
    }

    private async Task<MediaMetadata?> FetchTvMazeFallbackAsync(string query, CancellationToken ct)
    {
        try
        {
            using var doc = await FetchJsonAsync($"https://api.tvmaze.com/singlesearch/shows?q={Uri.EscapeDataString(query)}", null, MediaTimeout, ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var name = NullIfEmpty(GetStr(root, "name"));
            if (name == null) return null;

            var premiered = GetStr(root, "premiered");
            var ended = GetStr(root, "ended");
            var startY = premiered.Length >= 4 ? premiered[..4] : "";
            var endY = ended.Length >= 4 ? ended[..4] : "";
            var year = !string.IsNullOrEmpty(startY) ? (!string.IsNullOrEmpty(endY) ? $"{startY}–{endY}" : $"{startY}–") : null;
            var mins = GetLong(root, "averageRuntime");
            if (mins == 0) mins = GetLong(root, "runtime");

            string? poster = null;
            if (root.TryGetProperty("image", out var img) && img.ValueKind == JsonValueKind.Object)
                poster = NullIfEmpty(GetStr(img, "medium")) ?? NullIfEmpty(GetStr(img, "original"));

            string? rating = null;
            if (root.TryGetProperty("rating", out var rat) && rat.ValueKind == JsonValueKind.Object)
                rating = NullIfEmpty(GetStr(rat, "average"));

            var summaryRaw = NullIfEmpty(GetStr(root, "summary"));
            var summary = summaryRaw != null ? MultiSpaceRegex().Replace(HtmlTagRegex().Replace(summaryRaw, " "), " ").Trim() : null;

            string? imdb = null;
            if (root.TryGetProperty("externals", out var ext) && ext.ValueKind == JsonValueKind.Object)
                imdb = NullIfEmpty(GetStr(ext, "imdb"));

            return new MediaMetadata
            {
                Type = "series",
                Name = name,
                Poster = poster,
                Rating = rating,
                Year = year,
                Runtime = mins > 0 ? $"{mins} min" : null,
                Genres = GetStringList(root, "genres"),
                Description = summary,
                ImdbId = imdb
            };
        }
        catch
        {
            return null;
        }
    }

    private async Task<MediaMetadata?> ResolveMatchedMediaAsync(PrefetchedMedia? prefetched, List<TorrentResult> results, CancellationToken ct)
    {
        if (prefetched == null) return null;
        if (prefetched.Movie == null && prefetched.Series == null) return null;

        var sample = results.Take(20).ToList();
        if (sample.Count == 0) return null;

        var videoHits = sample.Count(r => VideoSignalRegex().IsMatch(r.Title));
        var seriesHits = sample.Count(r => SeriesSignalRegex().IsMatch(r.Title));
        if ((double)videoHits / sample.Count < 0.25) return null;

        var normQuery = NormalizeTitle(prefetched.Cleaned);
        var movieExact = prefetched.Movie != null && NormalizeTitle(prefetched.Movie.Name) == normQuery;
        var seriesExact = prefetched.Series != null && NormalizeTitle(prefetched.Series.Name) == normQuery;
        var episodic = seriesHits >= 2 || SeriesSignalRegex().IsMatch(prefetched.Cleaned);

        CatalogCandidate? chosen;
        if (seriesExact && (!movieExact || episodic)) chosen = prefetched.Series;
        else if (movieExact && !episodic) chosen = prefetched.Movie;
        else if (episodic && prefetched.Series != null) chosen = prefetched.Series;
        else if (movieExact) chosen = prefetched.Movie;
        else if (seriesExact) chosen = prefetched.Series;
        else chosen = episodic ? (prefetched.Series ?? prefetched.Movie) : (prefetched.Movie ?? prefetched.Series);

        if (chosen == null || !IsAcceptableMediaMatch(chosen.Name, prefetched.Cleaned)) return null;

        var full = await FetchFullCinemetaAsync(chosen, ct).ConfigureAwait(false);
        if (full != null) return full;
        if (chosen.Type == "series")
            return await FetchTvMazeFallbackAsync(prefetched.Cleaned, ct).ConfigureAwait(false);
        return null;
    }

    public static bool IsTorrentMatchingMedia(string torrentTitle, MediaMetadata media)
    {
        var normMedia = NormalizeTitle(media.Name);
        if (string.IsNullOrEmpty(normMedia)) return false;

        var withoutGroups = LeadingGroupTagRegex().Replace(torrentTitle ?? string.Empty, "").Trim();
        var normTorrent = NormalizeTitle(withoutGroups);
        if (normTorrent != normMedia && !normTorrent.StartsWith($"{normMedia} ", StringComparison.Ordinal))
            return false;

        if (media.Type == "movie" && SeriesSignalRegex().IsMatch(torrentTitle ?? ""))
            return false;

        if (!VideoSignalRegex().IsMatch(torrentTitle ?? "") && NonVideoMediaRegex().IsMatch(torrentTitle ?? ""))
            return false;

        if (media.Type == "movie" && !string.IsNullOrWhiteSpace(media.Year))
        {
            var my = YearRegex().Match(media.Year);
            var ty = YearRegex().Match(torrentTitle ?? "");
            if (my.Success && ty.Success &&
                int.TryParse(my.Value, out var mYear) &&
                int.TryParse(ty.Value, out var tYear) &&
                Math.Abs(mYear - tYear) > 1)
                return false;
        }

        return true;
    }

    public static int CountMagnetTrackers(string? magnetUri)
    {
        if (string.IsNullOrWhiteSpace(magnetUri)) return 0;
        var qIdx = magnetUri.IndexOf('?');
        if (qIdx < 0) return 0;

        var trackers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var query = magnetUri[(qIdx + 1)..];
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("tr=", StringComparison.OrdinalIgnoreCase) && part.Length > 3)
            {
                var tracker = Uri.UnescapeDataString(part[3..]).Trim();
                if (!string.IsNullOrWhiteSpace(tracker))
                    trackers.Add(tracker);
            }
        }
        return trackers.Count;
    }

    public static TorrentSpeedTier EvaluateSpeedTier(int seeds, int peers, int trackerCount, bool hasDirectMagnet)
    {
        if (seeds <= 0)
            return TorrentSpeedTier.Slow;

        var crowded = peers > Math.Max(seeds * 5, 40);

        if ((seeds >= 40 && trackerCount >= 5 && !crowded) ||
            (seeds >= 100 && trackerCount >= 3))
        {
            return TorrentSpeedTier.Fast;
        }

        if ((seeds >= 10 && trackerCount >= 3) ||
            (seeds >= 25 && (trackerCount >= 1 || !hasDirectMagnet)) ||
            (seeds >= 5 && trackerCount >= 8 && !crowded))
        {
            return TorrentSpeedTier.Moderate;
        }

        return TorrentSpeedTier.Slow;
    }

    public static bool IsLikelyStreamableTitle(string? title, string? provider = null, bool isExactMediaMatch = false)
    {
        var raw = (title ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw)) return false;

        // Hard non-streamable file extensions (ISO, PDF, archives, executables, books)
        if (HardNonStreamableExtRegex().IsMatch(raw))
            return false;

        if (isExactMediaMatch)
            return true;

        if (string.Equals(provider, "SubsPlease", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(provider, "EZTV", StringComparison.OrdinalIgnoreCase))
            return true;

        var hasVideoOrAudioSignal = VideoSignalRegex().IsMatch(raw) || AudioStreamSignalRegex().IsMatch(raw);
        if (NonStreamableKeywordRegex().IsMatch(raw) && !hasVideoOrAudioSignal)
            return false;

        return true;
    }

    public static void ApplySpeedEstimate(TorrentResult item)
    {
        item.IsLikelyStreamable = IsLikelyStreamableTitle(item.Title, item.Provider, item.IsExactMatch);
        var hasDirectMagnet = !string.IsNullOrWhiteSpace(item.Magnet) &&
                              item.Magnet.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        var trackerCount = CountMagnetTrackers(item.Magnet);
        item.TrackerCount = trackerCount;

        var trackerLabel = hasDirectMagnet
            ? $"{trackerCount} tracker{(trackerCount == 1 ? "" : "s")}"
            : "trackers pending resolution";

        if (item.HasUnknownSeeds && item.Seeds <= 0)
        {
            item.SpeedTier = trackerCount >= 5 ? TorrentSpeedTier.Moderate : TorrentSpeedTier.Slow;
            item.SpeedBadgeText = "Seeds: N/A";
            item.SpeedBadgeBackground = "#1E293B";
            item.SpeedBadgeBorder = "#475569";
            item.SpeedBadgeForeground = "#CBD5E1";
            item.SpeedBadgeTooltip = $"{item.Provider} omits live seeder counts · {trackerLabel}";
            return;
        }

        var tier = EvaluateSpeedTier(item.Seeds, item.Peers, trackerCount, hasDirectMagnet);
        item.SpeedTier = tier;

        switch (tier)
        {
            case TorrentSpeedTier.Fast:
                item.SpeedBadgeText = "Speed: Fast";
                item.SpeedBadgeBackground = "#052E16";
                item.SpeedBadgeBorder = "#15803D";
                item.SpeedBadgeForeground = "#4ADE80";
                item.SpeedBadgeTooltip = $"{item.Seeds} seeds · {trackerLabel} — Expected fast download";
                break;

            case TorrentSpeedTier.Moderate:
                item.SpeedBadgeText = "Speed: Moderate";
                item.SpeedBadgeBackground = "#2B1803";
                item.SpeedBadgeBorder = "#B45309";
                item.SpeedBadgeForeground = "#FCD34D";
                item.SpeedBadgeTooltip = $"{item.Seeds} seeds · {trackerLabel} — Expected moderate speed";
                break;

            default:
                item.SpeedBadgeText = "Speed: Slow";
                item.SpeedBadgeBackground = "#2A0B0E";
                item.SpeedBadgeBorder = "#991B1B";
                item.SpeedBadgeForeground = "#FCA5A5";
                item.SpeedBadgeTooltip = $"{item.Seeds} seeds · {trackerLabel} — Expected slow speed";
                break;
        }
    }

    public static List<TorrentResult> PartitionAndSortResults(List<TorrentResult> sortedBySeeds, MediaMetadata? media)
    {
        foreach (var item in sortedBySeeds)
            ApplySpeedEstimate(item);

        if (media == null)
            return sortedBySeeds.ToList();

        var matched = new List<TorrentResult>();
        var rest = new List<TorrentResult>();
        foreach (var item in sortedBySeeds)
        {
            if (IsTorrentMatchingMedia(item.Title, media))
            {
                item.IsExactMatch = true;
                item.IsLikelyStreamable = IsLikelyStreamableTitle(item.Title, item.Provider, isExactMediaMatch: true);
                matched.Add(item);
            }
            else
            {
                item.IsExactMatch = false;
                item.IsLikelyStreamable = IsLikelyStreamableTitle(item.Title, item.Provider, isExactMediaMatch: false);
                rest.Add(item);
            }
        }

        matched.Sort((a, b) => b.Seeds.CompareTo(a.Seeds));
        rest.Sort((a, b) => b.Seeds.CompareTo(a.Seeds));

        matched.AddRange(rest);
        return matched;
    }

    // ─── Public Cinemeta Catalog & Specific-Media Helpers (for Library) ─────

    public async Task<List<LibraryItem>> FetchCinemetaCatalogAsync(
        string type,
        string? genre = null,
        string? search = null,
        string? sourceReason = null,
        CancellationToken ct = default,
        int skip = 0)
    {
        var normalizedType = string.Equals(type, "series", StringComparison.OrdinalIgnoreCase) ? "series" : "movie";
        var skipSeg = skip > 0 ? $"/skip={skip}" : string.Empty;
        string url;
        if (!string.IsNullOrWhiteSpace(search))
            url = $"https://v3-cinemeta.strem.io/catalog/{normalizedType}/top/search={Uri.EscapeDataString(search.Trim())}{skipSeg}.json";
        else if (!string.IsNullOrWhiteSpace(genre))
            url = $"https://v3-cinemeta.strem.io/catalog/{normalizedType}/top/genre={Uri.EscapeDataString(genre.Trim())}{skipSeg}.json";
        else
            url = $"https://v3-cinemeta.strem.io/catalog/{normalizedType}/top{skipSeg}.json";

        try
        {
            using var doc = await FetchJsonAsync(url, null, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("metas", out var metas) || metas.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<LibraryItem>();
            foreach (var meta in metas.EnumerateArray())
            {
                if (meta.ValueKind != JsonValueKind.Object) continue;
                var item = ParseCinemetaLibraryItem(meta, normalizedType, sourceReason);
                if (item != null)
                    list.Add(item);
            }
            return list;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    public async Task<LibraryItem?> FetchFullCinemetaItemAsync(
        string type,
        string imdbId,
        string? sourceReason = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imdbId) || !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            return null;

        var normalizedType = string.Equals(type, "series", StringComparison.OrdinalIgnoreCase) ? "series" : "movie";
        var url = $"https://v3-cinemeta.strem.io/meta/{normalizedType}/{Uri.EscapeDataString(imdbId.Trim())}.json";
        try
        {
            using var doc = await FetchJsonAsync(url, null, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("meta", out var m) || m.ValueKind != JsonValueKind.Object)
                return null;

            return ParseCinemetaLibraryItem(m, normalizedType, sourceReason);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static LibraryItem? ParseCinemetaLibraryItem(JsonElement m, string fallbackType, string? sourceReason)
    {
        var id = NullIfEmpty(GetStr(m, "imdb_id")) ?? NullIfEmpty(GetStr(m, "id"));
        var name = NullIfEmpty(GetStr(m, "name"));
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            return null;

        var rawType = NullIfEmpty(GetStr(m, "type")) ?? fallbackType;
        var itemType = string.Equals(rawType, "series", StringComparison.OrdinalIgnoreCase) ? "series" : "movie";
        var episodes = ParseCinemetaEpisodes(m);
        var seasonsCount = episodes.Where(e => e.Season > 0).Select(e => e.Season).Distinct().Count();
        var genres = GetStringList(m, "genres");
        if (genres.Count == 0) genres = GetStringList(m, "genre");
        var year = NullIfEmpty(GetStr(m, "releaseInfo")) ?? NullIfEmpty(GetStr(m, "year"));

        return new LibraryItem
        {
            ImdbId = id,
            Type = itemType,
            Name = name,
            Poster = NullIfEmpty(GetStr(m, "poster")),
            Background = NullIfEmpty(GetStr(m, "background")),
            Rating = NullIfEmpty(GetStr(m, "imdbRating")),
            Year = year,
            Runtime = NullIfEmpty(GetStr(m, "runtime")),
            Genres = genres,
            Director = NullIfEmptyList(GetStringList(m, "director").Take(3).ToList()),
            Cast = NullIfEmptyList(GetStringList(m, "cast").Take(5).ToList()),
            Description = NullIfEmpty(GetStr(m, "description")),
            Country = NullIfEmpty(GetStr(m, "country")),
            Awards = NullIfEmpty(GetStr(m, "awards")),
            EpisodesCount = episodes.Count > 0 ? episodes.Count : null,
            SeasonsCount = seasonsCount > 0 ? seasonsCount : null,
            Episodes = episodes,
            SourceReason = sourceReason
        };
    }

    private static List<LibraryEpisodeInfo> ParseCinemetaEpisodes(JsonElement metaObj)
    {
        var list = new List<LibraryEpisodeInfo>();
        if (!metaObj.TryGetProperty("videos", out var videos) || videos.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var v in videos.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Object) continue;
            var season = v.TryGetProperty("season", out var sEl) && sEl.TryGetInt32(out var sNum) ? sNum : 0;
            var episode = v.TryGetProperty("episode", out var eEl) && eEl.TryGetInt32(out var eNum)
                ? eNum
                : (v.TryGetProperty("number", out var nEl) && nEl.TryGetInt32(out var nNum) ? nNum : 0);

            if (season < 0 || (season == 0 && episode == 0))
                continue;

            var epTitle = NullIfEmpty(GetStr(v, "name")) ?? NullIfEmpty(GetStr(v, "title")) ?? $"Episode {episode}";
            var released = FormatTimeValue(NullIfEmpty(GetStr(v, "released")), "isoDatePrefix");

            list.Add(new LibraryEpisodeInfo
            {
                Id = NullIfEmpty(GetStr(v, "id")) ?? $"{season}:{episode}",
                Season = season,
                Episode = episode,
                Title = epTitle,
                Overview = NullIfEmpty(GetStr(v, "overview")) ?? NullIfEmpty(GetStr(v, "description")),
                Thumbnail = NullIfEmpty(GetStr(v, "thumbnail")),
                Released = NullIfEmpty(released)
            });
        }

        return list
            .OrderBy(e => e.Season == 0 ? int.MaxValue : e.Season)
            .ThenBy(e => e.Episode)
            .ToList();
    }

    /// <summary>
    /// Searches public providers and exact Stremio/Torrentio endpoints for a specific movie
    /// or series episode identified by Library metadata.
    /// </summary>
    public async Task<SearchResponse> SearchForSpecificMediaAsync(
        MediaMetadata media,
        int? season = null,
        int? episode = null,
        string? customQueryOverride = null,
        CancellationToken ct = default)
    {
        var query = !string.IsNullOrWhiteSpace(customQueryOverride)
            ? customQueryOverride.Trim()
            : string.Equals(media.Type, "series", StringComparison.OrdinalIgnoreCase) && season.HasValue && episode.HasValue
                ? $"{media.Name} S{season.Value:00}E{episode.Value:00}".Trim()
                : media.Name.Trim();

        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Media title cannot be empty.");

        ct.ThrowIfCancellationRequested();

        var cacheKey = $"media|{media.ImdbId ?? media.Name}|{season}|{episode}|{query}";
        if (_searchCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.Response;

        var config = CurrentConfig;
        var sw = Stopwatch.StartNew();

        var queryProviders = config.Providers
            .Where(p => !string.Equals(p.Type, "stremio", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var stremioProviders = config.Providers
            .Where(p => string.Equals(p.Type, "stremio", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var providerTasks = queryProviders.Select(async provider =>
        {
            var pSw = Stopwatch.StartNew();
            try
            {
                var items = string.Equals(provider.Type, "json", StringComparison.OrdinalIgnoreCase)
                    ? await RunJsonProviderAsync(provider, query, config.DefaultTrackers, ct).ConfigureAwait(false)
                    : await RunHtmlProviderAsync(provider, query, config.DefaultTrackers, ct).ConfigureAwait(false);
                pSw.Stop();

                foreach (var item in items)
                    ApplySpeedEstimate(item);

                return (
                    Stat: new ProviderStat
                    {
                        Name = provider.Name,
                        Status = items.Count > 0 ? "ok" : "empty",
                        Count = items.Count,
                        DurationMs = pSw.ElapsedMilliseconds
                    },
                    Items: items);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                pSw.Stop();
                return (
                    Stat: new ProviderStat { Name = provider.Name, Status = "timeout", Count = 0, DurationMs = pSw.ElapsedMilliseconds, Error = "Timed out" },
                    Items: new List<TorrentResult>());
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                pSw.Stop();
                var (status, detail) = ClassifyProviderFailure(ex);
                return (
                    Stat: new ProviderStat { Name = provider.Name, Status = status, Count = 0, DurationMs = pSw.ElapsedMilliseconds, Error = detail },
                    Items: new List<TorrentResult>());
            }
        }).ToArray();

        var stremioTask = RunStremioForExactMediaAsync(
            stremioProviders,
            media.ImdbId,
            media.Type,
            season,
            episode,
            config.DefaultTrackers,
            ct);

        var settled = await Task.WhenAll(providerTasks).ConfigureAwait(false);
        var stremioSettled = await stremioTask.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var providerStats = settled.Select(s => s.Stat).ToList();
        var rawResults = settled.SelectMany(s => s.Items).ToList();
        foreach (var entry in stremioSettled)
        {
            providerStats.Add(entry.Stat);
            rawResults.AddRange(entry.Items);
        }

        var sortedBySeeds = rawResults.OrderByDescending(r => r.Seeds).ToList();
        var results = PartitionAndSortResults(sortedBySeeds, media);
        sw.Stop();

        var response = new SearchResponse
        {
            Query = query,
            TotalRawHits = rawResults.Count,
            Results = results,
            ProviderStats = providerStats,
            Media = media,
            DurationMs = sw.ElapsedMilliseconds
        };

        PutCacheEntry(cacheKey, response);
        return response;
    }

    private async Task<List<(ProviderStat Stat, List<TorrentResult> Items)>> RunStremioForExactMediaAsync(
        IReadOnlyList<ProviderDefinition> stremioProviders,
        string? imdbId,
        string mediaType,
        int? season,
        int? episode,
        IReadOnlyList<string> defaultTrackers,
        CancellationToken ct)
    {
        var output = new List<(ProviderStat Stat, List<TorrentResult> Items)>();
        if (stremioProviders.Count == 0 ||
            string.IsNullOrWhiteSpace(imdbId) ||
            !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
        {
            return output;
        }

        var isSeries = string.Equals(mediaType, "series", StringComparison.OrdinalIgnoreCase);
        var tasks = stremioProviders.Select(async provider =>
        {
            string? endpoint = null;
            if (!isSeries && !string.IsNullOrWhiteSpace(provider.MovieUrlTemplate))
            {
                endpoint = provider.MovieUrlTemplate.Replace("{{imdbId}}", Uri.EscapeDataString(imdbId), StringComparison.Ordinal);
            }
            else if (isSeries && !string.IsNullOrWhiteSpace(provider.SeriesUrlTemplate))
            {
                var tmpl = provider.SeriesUrlTemplate.Replace("{{imdbId}}", Uri.EscapeDataString(imdbId), StringComparison.Ordinal);
                if (season.HasValue && episode.HasValue)
                {
                    tmpl = tmpl.Replace(":1:1.json", $":{season.Value}:{episode.Value}.json", StringComparison.Ordinal);
                }
                endpoint = tmpl;
            }

            if (string.IsNullOrWhiteSpace(endpoint))
                return ((ProviderStat Stat, List<TorrentResult> Items)?)null;

            var sw = Stopwatch.StartNew();
            try
            {
                using var doc = await FetchJsonAsync(endpoint, null, ProviderTimeout, ct).ConfigureAwait(false);
                var items = ParseTorrentioStreamsJson(doc.RootElement, defaultTrackers, provider.Name, provider.IdPrefix);
                foreach (var item in items)
                    ApplySpeedEstimate(item);
                sw.Stop();
                return (new ProviderStat
                {
                    Name = provider.Name,
                    Status = items.Count > 0 ? "ok" : "empty",
                    Count = items.Count,
                    DurationMs = sw.ElapsedMilliseconds
                }, items);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                sw.Stop();
                var (status, detail) = ClassifyProviderFailure(ex);
                return (new ProviderStat
                {
                    Name = provider.Name,
                    Status = status,
                    Count = 0,
                    DurationMs = sw.ElapsedMilliseconds,
                    Error = detail
                }, new List<TorrentResult>());
            }
        }).ToArray();

        var settled = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var entry in settled)
        {
            if (entry.HasValue)
                output.Add(entry.Value);
        }
        return output;
    }

    // ─── Unified & Progressive Search + Bounded TTL Cache ────────────────────

    public Task<SearchResponse> SearchAllAsync(string rawQuery, CancellationToken ct = default)
        => SearchProgressiveAsync(rawQuery, onProviderCompleted: null, onMediaResolved: null, bypassCache: false, ct);

    public async Task<SearchResponse> SearchProgressiveAsync(
        string rawQuery,
        Action<ProviderStat, IReadOnlyList<TorrentResult>>? onProviderCompleted = null,
        Action<MediaMetadata?>? onMediaResolved = null,
        bool bypassCache = false,
        CancellationToken ct = default)
    {
        var query = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Search query cannot be empty.");

        ct.ThrowIfCancellationRequested();

        if (!bypassCache && _searchCache.TryGetValue(query, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Response;
        }

        var config = CurrentConfig;
        var sw = Stopwatch.StartNew();
        var mediaTask = PrefetchMediaAsync(query, ct);

        var queryProviders = config.Providers
            .Where(p => !string.Equals(p.Type, "stremio", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var stremioProviders = config.Providers
            .Where(p => string.Equals(p.Type, "stremio", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var providerTasks = queryProviders.Select(async provider =>
        {
            var pSw = Stopwatch.StartNew();
            try
            {
                var items = string.Equals(provider.Type, "json", StringComparison.OrdinalIgnoreCase)
                    ? await RunJsonProviderAsync(provider, query, config.DefaultTrackers, ct).ConfigureAwait(false)
                    : await RunHtmlProviderAsync(provider, query, config.DefaultTrackers, ct).ConfigureAwait(false);
                pSw.Stop();

                foreach (var item in items)
                    ApplySpeedEstimate(item);

                var stat = new ProviderStat
                {
                    Name = provider.Name,
                    Status = items.Count > 0 ? "ok" : "empty",
                    Count = items.Count,
                    DurationMs = pSw.ElapsedMilliseconds
                };
                if (!ct.IsCancellationRequested)
                    onProviderCompleted?.Invoke(stat, items);

                return (Stat: stat, Items: items);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                pSw.Stop();
                var stat = new ProviderStat { Name = provider.Name, Status = "timeout", Count = 0, DurationMs = pSw.ElapsedMilliseconds, Error = "Timed out" };
                onProviderCompleted?.Invoke(stat, Array.Empty<TorrentResult>());
                return (Stat: stat, Items: new List<TorrentResult>());
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                pSw.Stop();
                var (status, detail) = ClassifyProviderFailure(ex);
                var stat = new ProviderStat
                {
                    Name = provider.Name,
                    Status = status,
                    Count = 0,
                    DurationMs = pSw.ElapsedMilliseconds,
                    Error = detail
                };
                onProviderCompleted?.Invoke(stat, Array.Empty<TorrentResult>());
                return (Stat: stat, Items: new List<TorrentResult>());
            }
        }).ToArray();

        var stremioTask = RunStremioProvidersFromPrefetchAsync(stremioProviders, mediaTask, config.DefaultTrackers, onProviderCompleted, ct);

        var settled = await Task.WhenAll(providerTasks).ConfigureAwait(false);
        var stremioSettled = await stremioTask.ConfigureAwait(false);
        var prefetched = await mediaTask.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var providerStats = settled.Select(s => s.Stat).ToList();
        var rawResults = settled.SelectMany(s => s.Items).ToList();
        foreach (var entry in stremioSettled)
        {
            providerStats.Add(entry.Stat);
            rawResults.AddRange(entry.Items);
        }
        var sortedBySeeds = rawResults.OrderByDescending(r => r.Seeds).ToList();

        var media = await ResolveMatchedMediaAsync(prefetched, sortedBySeeds, ct).ConfigureAwait(false);
        if (!ct.IsCancellationRequested)
            onMediaResolved?.Invoke(media);

        var results = PartitionAndSortResults(sortedBySeeds, media);
        sw.Stop();

        var response = new SearchResponse
        {
            Query = query,
            TotalRawHits = rawResults.Count,
            Results = results,
            ProviderStats = providerStats,
            Media = media,
            DurationMs = sw.ElapsedMilliseconds
        };

        PutCacheEntry(query, response);
        return response;
    }

    // ─── Declarative Stremio/IMDb Multi-Tracker Addon Providers ──────────────

    private async Task<List<(ProviderStat Stat, List<TorrentResult> Items)>> RunStremioProvidersFromPrefetchAsync(
        IReadOnlyList<ProviderDefinition> stremioProviders,
        Task<PrefetchedMedia?> mediaTask,
        IReadOnlyList<string> defaultTrackers,
        Action<ProviderStat, IReadOnlyList<TorrentResult>>? onProviderCompleted,
        CancellationToken ct)
    {
        var output = new List<(ProviderStat Stat, List<TorrentResult> Items)>();
        if (stremioProviders.Count == 0) return output;

        PrefetchedMedia? prefetched;
        try
        {
            prefetched = await mediaTask.ConfigureAwait(false);
        }
        catch
        {
            return output;
        }

        if (prefetched == null) return output;

        var movieId = prefetched.Movie?.Id is { Length: > 2 } mId && mId.StartsWith("tt", StringComparison.OrdinalIgnoreCase) ? mId : null;
        var seriesId = prefetched.Series?.Id is { Length: > 2 } sId && sId.StartsWith("tt", StringComparison.OrdinalIgnoreCase) ? sId : null;
        if (movieId == null && seriesId == null) return output;

        var tasks = stremioProviders.Select(async provider =>
        {
            var endpoints = new List<string>();
            if (movieId != null && !string.IsNullOrWhiteSpace(provider.MovieUrlTemplate))
                endpoints.Add(provider.MovieUrlTemplate.Replace("{{imdbId}}", Uri.EscapeDataString(movieId), StringComparison.Ordinal));
            if (seriesId != null && !string.IsNullOrWhiteSpace(provider.SeriesUrlTemplate))
                endpoints.Add(provider.SeriesUrlTemplate.Replace("{{imdbId}}", Uri.EscapeDataString(seriesId), StringComparison.Ordinal));

            if (endpoints.Count == 0)
                return ((ProviderStat Stat, List<TorrentResult> Items)?)null;

            var sw = Stopwatch.StartNew();
            try
            {
                var endpointTasks = endpoints.Select(async url =>
                {
                    try
                    {
                        using var doc = await FetchJsonAsync(url, null, ProviderTimeout, ct).ConfigureAwait(false);
                        return ParseTorrentioStreamsJson(doc.RootElement, defaultTrackers, provider.Name, provider.IdPrefix);
                    }
                    catch
                    {
                        return new List<TorrentResult>();
                    }
                });

                var lists = await Task.WhenAll(endpointTasks).ConfigureAwait(false);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var merged = new List<TorrentResult>();
                foreach (var item in lists.SelectMany(l => l))
                {
                    if (seen.Add(item.Id))
                    {
                        ApplySpeedEstimate(item);
                        merged.Add(item);
                    }
                }

                sw.Stop();
                var stat = new ProviderStat
                {
                    Name = provider.Name,
                    Status = merged.Count > 0 ? "ok" : "empty",
                    Count = merged.Count,
                    DurationMs = sw.ElapsedMilliseconds
                };
                if (!ct.IsCancellationRequested)
                    onProviderCompleted?.Invoke(stat, merged);

                return (stat, merged);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                sw.Stop();
                var (status, detail) = ClassifyProviderFailure(ex);
                var stat = new ProviderStat { Name = provider.Name, Status = status, Count = 0, DurationMs = sw.ElapsedMilliseconds, Error = detail };
                onProviderCompleted?.Invoke(stat, Array.Empty<TorrentResult>());
                return (stat, new List<TorrentResult>());
            }
        }).ToArray();

        var settled = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var entry in settled)
        {
            if (entry.HasValue)
                output.Add(entry.Value);
        }
        return output;
    }

    public static List<TorrentResult> ParseTorrentioStreamsJson(
        JsonElement root,
        IReadOnlyList<string>? trackers = null,
        string providerName = "Torrentio",
        string? idPrefix = "torrentio")
    {
        var results = new List<TorrentResult>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("streams", out var streams) ||
            streams.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        var baseTrackers = trackers is { Count: > 0 } ? trackers : DefaultTrackers;
        var prefix = !string.IsNullOrWhiteSpace(idPrefix) ? idPrefix! : providerName.ToLowerInvariant();
        var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var stream in streams.EnumerateArray())
        {
            if (stream.ValueKind != JsonValueKind.Object) continue;
            var hash = GetStr(stream, "infoHash").Trim();
            if (!HexHashRegex().IsMatch(hash) || !seenHashes.Add(hash)) continue;

            var rawTitleBlock = GetStr(stream, "title");
            var lines = rawTitleBlock.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var title = lines.Length > 0 ? lines[0] : string.Empty;

            int? fileIdx = null;
            if (stream.TryGetProperty("fileIdx", out var rootIdxEl) && rootIdxEl.TryGetInt32(out var rootIdx) && rootIdx >= 0)
                fileIdx = rootIdx;

            if (stream.TryGetProperty("behaviorHints", out var hints) && hints.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrWhiteSpace(title))
                    title = GetStr(hints, "filename").Trim();
                if (!fileIdx.HasValue && hints.TryGetProperty("fileIdx", out var hintIdxEl) && hintIdxEl.TryGetInt32(out var hintIdx) && hintIdx >= 0)
                    fileIdx = hintIdx;
            }
            if (string.IsNullOrWhiteSpace(title)) continue;

            var seeds = 0;
            var seedMatch = TorrentioSeedsRegex().Match(rawTitleBlock);
            if (seedMatch.Success)
                seeds = ParseIntSafe(seedMatch.Groups[1].Value);

            long sizeBytes = 0;
            var sizeStr = "N/A";
            var sizeMatch = TorrentioSizeRegex().Match(rawTitleBlock);
            if (sizeMatch.Success)
            {
                sizeStr = sizeMatch.Groups[1].Value.Trim();
                sizeBytes = ParseSizeToBytes(sizeStr);
                if (sizeBytes > 0) sizeStr = HumanizeSize(sizeBytes);
            }

            var mergedTrackers = new List<string>(baseTrackers);
            if (stream.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
            {
                foreach (var src in sources.EnumerateArray())
                {
                    if (src.ValueKind != JsonValueKind.String) continue;
                    var s = src.GetString() ?? string.Empty;
                    if (s.StartsWith("tracker:", StringComparison.OrdinalIgnoreCase))
                    {
                        var tr = s["tracker:".Length..].Trim();
                        if (!string.IsNullOrWhiteSpace(tr) && !mergedTrackers.Contains(tr, StringComparer.OrdinalIgnoreCase))
                            mergedTrackers.Add(tr);
                    }
                }
            }

            results.Add(new TorrentResult
            {
                Id = $"{prefix}-{hash[..12].ToLowerInvariant()}",
                Title = title,
                Provider = providerName,
                Size = sizeStr,
                SizeBytes = sizeBytes,
                Seeds = seeds,
                Peers = 0,
                Time = string.Empty,
                Magnet = BuildMagnet(hash, title, mergedTrackers),
                PreferredFileIndex = fileIdx
            });
        }

        return results;
    }

    private void PutCacheEntry(string query, SearchResponse response)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _searchCache)
        {
            if (kvp.Value.ExpiresAt <= now)
                _searchCache.TryRemove(kvp.Key, out _);
        }

        while (_searchCache.Count >= MaxCacheEntries)
        {
            var oldest = _searchCache.OrderBy(k => k.Value.ExpiresAt).FirstOrDefault().Key;
            if (oldest == null) break;
            _searchCache.TryRemove(oldest, out _);
        }

        _searchCache[query] = (response, now.Add(CacheTtl));
    }

    public static (string Status, string Detail) ClassifyProviderFailure(Exception ex)
    {
        if (ex is TaskCanceledException or OperationCanceledException or TimeoutException ||
            ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return ("timeout", "Timed out");
        }

        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is AuthenticationException ||
                cur is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionRefused } ||
                cur.Message.Contains("SSL connection", StringComparison.OrdinalIgnoreCase) ||
                cur.Message.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase))
            {
                return ("error", "Blocked by network/ISP");
            }
        }

        if (ex is HttpRequestException { StatusCode: { } code })
        {
            return ("error", $"HTTP {(int)code}");
        }

        return ("error", string.IsNullOrWhiteSpace(ex.Message) ? "Unavailable" : ex.Message);
    }

    public async Task<string> ResolveMagnetLinkAsync(string descUrl, string title = "", CancellationToken ct = default)
    {
        var config = CurrentConfig;
        if (!Uri.TryCreate(descUrl, UriKind.Absolute, out var parsed))
            throw new ArgumentException("Invalid torrent detail URL.");
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Unsupported URL protocol.");

        var allowedHosts = new HashSet<string>(config.AllowedMagnetHosts, StringComparer.OrdinalIgnoreCase);
        if (!allowedHosts.Contains(parsed.Host))
            throw new InvalidOperationException($"Host \"{parsed.Host}\" is not an allowlisted torrent provider.");

        var html = await FetchTextAsync(parsed.ToString(), TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        return await ExtractMagnetFromDetailHtmlAsync(html, config, title, ct).ConfigureAwait(false);
    }

    public static async Task<string> ExtractMagnetFromDetailHtmlAsync(
        string html,
        ProvidersConfig config,
        string title = "",
        CancellationToken ct = default)
    {
        var resolver = config.MagnetResolver ?? new MagnetResolverConfig
        {
            DirectMagnetSelector = "a[href^=\"magnet:?xt=urn:btih:\"]",
            InfoHashSelector = ".infohash-box span",
            RawMagnetRegex = @"magnet:\?xt=urn:btih:[A-Za-z0-9]{32,40}[^""'\s<>]*"
        };

        using var doc = await HtmlContext.OpenAsync(req => req.Content(html), ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(resolver.DirectMagnetSelector))
        {
            var direct = doc.QuerySelector(resolver.DirectMagnetSelector)?.GetAttribute("href");
            if (!string.IsNullOrWhiteSpace(direct)) return WebUtility.HtmlDecode(direct);
        }

        if (!string.IsNullOrWhiteSpace(resolver.InfoHashSelector))
        {
            var hashSpan = doc.QuerySelector(resolver.InfoHashSelector)?.TextContent?.Trim();
            if (!string.IsNullOrWhiteSpace(hashSpan) && HexHashRegex().IsMatch(hashSpan))
                return BuildMagnet(hashSpan, string.IsNullOrWhiteSpace(title) ? "MyTorrent" : title, config.DefaultTrackers);
        }

        var rawMatch = Regex.Match(html, resolver.RawMagnetRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
        if (rawMatch.Success) return WebUtility.HtmlDecode(rawMatch.Value);

        throw new InvalidOperationException("Could not locate magnet link on provider page.");
    }

    // ─── JSON & Regex Helpers ────────────────────────────────────────────────

    private static string GetStr(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return string.Empty;
        return ElementToString(v);
    }

    private static long GetLong(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var ls)) return ls;
        return 0;
    }

    private static List<string> GetStringList(JsonElement el, string prop)
    {
        var list = new List<string>();
        if (!el.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                list.Add(item.GetString()!);
        }
        return list;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static List<string>? NullIfEmptyList(List<string> list) => list.Count == 0 ? null : list;

    [GeneratedRegex(@"\{\{([^}]+)\}\}")]
    private static partial Regex TemplateTokenRegex();

    [GeneratedRegex(@"^([\d.,]+)\s*(b|kb|kib|mb|mib|gb|gib|tb|tib)?", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"[^a-z0-9\s]")]
    private static partial Regex NonAlphaNumRegex();

    [GeneratedRegex(@"^(\s*\[[^\]]+\]\s*)+")]
    private static partial Regex LeadingGroupTagRegex();

    [GeneratedRegex(@"\bS\d{1,2}(?:E\d{1,2})?\b|\bSeason\s*\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpCleanupRegex();

    [GeneratedRegex(@"\b(2160p|1080p|720p|480p|4k|uhd|bluray|bdrip|brrip|web-dl|webrip|hdrip|dvdrip|x264|x265|hevc)\b", RegexOptions.IgnoreCase)]
    private static partial Regex QualityCleanupRegex();

    [GeneratedRegex(@"\b(19\d{2}|20\d{2})\b")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"\b(2160p|1080p|720p|480p|4k|uhd|bluray|bdrip|brrip|web-dl|webrip|dvdrip|hdrip|hdtv|x264|x265|hevc|yify|yts|s\d{1,2}e\d{1,2}|s\d{2}|season\s*\d+|complete\s+series|mkv|mp4)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VideoSignalRegex();

    [GeneratedRegex(@"\b(s\d{1,2}e\d{1,2}|s\d{2}|season\s*\d+|complete\s+series)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeriesSignalRegex();

    [GeneratedRegex(@"\.(iso|img|exe|msi|dmg|pkg|apk|deb|rpm|pdf|epub|mobi|cbr|cbz|doc|docx|xls|xlsx|zip|rar|7z|tar|gz|xz|bin|nsp|xci)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HardNonStreamableExtRegex();

    [GeneratedRegex(@"\b(ubuntu|debian|archlinux|fedora|mint|kali|centos|manjaro|linux|windows\s*\d*|windows\s+vista|windows\s+xp|macos|vmware|virtualbox|installer|firmware|driver|ebook|true\s+pdf|handbook|complete\s+guide|manual|fitgirl|dodi|elamigos|skidrow|codex|keygen|crack|patch|repack|portable|build\s+\d+|x86[-_]64|amd64|i386|arm64)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonStreamableKeywordRegex();

    [GeneratedRegex(@"\b(mp3|flac|aac|opus|wav|ogg|m4a|ntsc|pal|surround|dual\s+audio|subbed|dubbed|remux|av1|hdr|dolby|atmos)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AudioStreamSignalRegex();

    [GeneratedRegex(@"\b(ubuntu|debian|archlinux|fedora|mint|kali|linux|iso|windows\s*\d*|macos|apk|exe|dmg|msi|software|installer|firmware|driver|blender|libreoffice|gimp|ebook|pdf|epub)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonMediaQueryRegex();

    [GeneratedRegex(@"\b(soundtrack|ost|score|audiobook|discography|flac|mp3)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonVideoMediaRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"^[A-Fa-f0-9]{40}$")]
    private static partial Regex HexHashRegex();

    [GeneratedRegex(@"👤\s*(\d+)")]
    private static partial Regex TorrentioSeedsRegex();

    [GeneratedRegex(@"💾\s*([\d.,]+\s*(?:TB|GB|MB|KB|TiB|GiB|MiB|KiB|B))", RegexOptions.IgnoreCase)]
    private static partial Regex TorrentioSizeRegex();
}
