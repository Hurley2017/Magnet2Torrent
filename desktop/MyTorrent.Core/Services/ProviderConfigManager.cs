using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using MyTorrent.Models;

namespace MyTorrent.Services;

/// <summary>
/// Manages versioned declarative providers.json loading, strict validation,
/// SemVer comparison, non-intrusive background update checks, and user-confirmed
/// atomic download & hot-reload with safe fallback to the build-time embedded config.
/// </summary>
public sealed class ProviderConfigManager
{
    public const int SupportedSchemaVersion = 1;
    private const string EmbeddedResourceName = "MyTorrent.Core.providers.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly object _sync = new();
    private readonly HttpClient _http;
    private readonly bool _allowLoopbackForTesting;
    private readonly ProvidersConfig _builtInConfig;

    private ProvidersConfig _activeConfig;
    private ProviderConfigSource _activeSource;
    private ProviderUpdateInfo? _pendingUpdate;

    public string CacheFilePath { get; }
    public string BuiltInVersion => _builtInConfig.Version;

    public ProvidersConfig ActiveConfig
    {
        get { lock (_sync) return _activeConfig; }
    }

    public string ActiveVersion
    {
        get { lock (_sync) return _activeConfig.Version; }
    }

    public ProviderConfigSource ActiveSource
    {
        get { lock (_sync) return _activeSource; }
    }

    public ProviderUpdateInfo? PendingUpdate
    {
        get { lock (_sync) return _pendingUpdate; }
    }

    public event Action<ProviderUpdateInfo>? UpdateAvailable;
    public event Action<ProvidersConfig, ProviderConfigSource>? ConfigReloaded;

    public ProviderConfigManager(
        string appDataDirectory,
        HttpClient? httpClient = null,
        string? embeddedJsonOverride = null,
        bool allowLoopbackForTesting = false)
    {
        Directory.CreateDirectory(appDataDirectory);
        CacheFilePath = Path.Combine(appDataDirectory, "providers.cache.json");
        _http = httpClient ?? CreateDefaultHttpClient();
        _allowLoopbackForTesting = allowLoopbackForTesting;

        var embeddedJson = embeddedJsonOverride ?? ReadEmbeddedProvidersJson();
        if (!TryValidateConfigJson(embeddedJson, allowLoopbackForTesting, out var builtIn, out var err) || builtIn == null)
            throw new InvalidOperationException($"Embedded providers.json is invalid: {err}");

        _builtInConfig = builtIn;
        _activeConfig = builtIn;
        _activeSource = ProviderConfigSource.BuiltIn;

        TryLoadHigherVersionCacheOnStartup();
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            // Never follow redirects: a user-supplied HTTPS config URL could otherwise 302 to a
            // loopback / private-network target and bypass the host allowlist.
            AllowAutoRedirect = false,
            // Validate the *resolved* IPs at connect time (defends against DNS names that resolve
            // to loopback/private addresses, and DNS rebinding between validation and connection).
            ConnectCallback = ConnectToPublicEndpointAsync,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MyTorrent-Desktop/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        return client;
    }

    private static async ValueTask<Stream> ConnectToPublicEndpointAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

        var allowed = addresses.Where(a => !IsPrivateOrLoopbackAddress(a)).ToArray();
        if (allowed.Length == 0)
            throw new HttpRequestException($"Host '{host}' resolves only to private or loopback addresses and is not permitted.");

        Exception? last = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                last = ex;
            }
        }

        throw new HttpRequestException($"Unable to connect to '{host}'.", last);
    }

    public static string ReadEmbeddedProvidersJson()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource '{EmbeddedResourceName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void TryLoadHigherVersionCacheOnStartup()
    {
        if (!File.Exists(CacheFilePath)) return;
        try
        {
            var cachedJson = File.ReadAllText(CacheFilePath);
            if (!TryValidateConfigJson(cachedJson, _allowLoopbackForTesting, out var cached, out _) || cached == null)
                return;

            // Newer build-time embedded config always supersedes older downloaded cache
            if (CompareSemVer(cached.Version, _builtInConfig.Version) > 0)
            {
                _activeConfig = cached;
                _activeSource = ProviderConfigSource.Downloaded;
            }
        }
        catch
        {
            // Keep safe built-in config on corrupt cache
        }
    }

    /// <summary>
    /// Checks remote providers.json without overwriting active config.
    /// Raises UpdateAvailable if remote SemVer is strictly newer than ActiveVersion.
    /// </summary>
    public async Task<ProviderUpdateInfo?> CheckForUpdateAsync(string? configuredRemoteUrl = null, CancellationToken ct = default)
    {
        var urls = new List<string>();
        var primary = !string.IsNullOrWhiteSpace(configuredRemoteUrl)
            ? configuredRemoteUrl.Trim()
            : ActiveConfig.DefaultRemoteUrl?.Trim();

        if (!string.IsNullOrWhiteSpace(primary))
            urls.Add(primary!);

        // Use fallback mirror only when using default URL or when fallback differs
        var fallback = ActiveConfig.FallbackRemoteUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(fallback) &&
            !urls.Contains(fallback!, StringComparer.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(configuredRemoteUrl) ||
             string.Equals(configuredRemoteUrl.Trim(), ActiveConfig.DefaultRemoteUrl?.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            urls.Add(fallback!);
        }

        if (urls.Count == 0)
            return null;

        Exception? lastError = null;
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsAllowedRemoteConfigUrl(url, _allowLoopbackForTesting, out var urlError))
            {
                lastError = new InvalidOperationException(urlError);
                continue;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
                res.EnsureSuccessStatusCode();

                // Defense in depth for injected clients that follow redirects: the final URL must
                // still satisfy the same HTTPS / non-private host policy.
                var finalUri = res.RequestMessage?.RequestUri;
                if (finalUri != null &&
                    !IsAllowedRemoteConfigUrl(finalUri.AbsoluteUri, _allowLoopbackForTesting, out var redirectErr))
                    throw new InvalidOperationException($"Redirect target rejected: {redirectErr}");

                var payload = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (payload.Length > 1_048_576) // 1 MB safety cap
                    throw new InvalidOperationException("Remote provider config exceeds 1 MB limit.");

                if (!TryValidateConfigJson(payload, _allowLoopbackForTesting, out var parsed, out var valError) || parsed == null)
                    throw new InvalidOperationException($"Invalid remote provider config: {valError}");

                var currentVersion = ActiveVersion;
                if (CompareSemVer(parsed.Version, currentVersion) > 0)
                {
                    var info = new ProviderUpdateInfo(
                        CurrentVersion: currentVersion,
                        AvailableVersion: parsed.Version,
                        ReleaseNotes: parsed.ReleaseNotes ?? "Updated torrent provider selectors and mirrors.",
                        RemoteUrl: url,
                        RawJson: payload);

                    lock (_sync)
                    {
                        _pendingUpdate = info;
                    }

                    UpdateAvailable?.Invoke(info);
                    return info;
                }

                lock (_sync)
                {
                    _pendingUpdate = null;
                }
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        if (lastError != null)
            throw lastError;

        return null;
    }

    /// <summary>
    /// User-confirmed download & hot-reload: validates, persists atomically to providers.cache.json,
    /// swaps active config, and fires ConfigReloaded with zero restart required.
    /// </summary>
    public async Task<ProvidersConfig> DownloadAndApplyUpdateAsync(
        ProviderUpdateInfo? update = null,
        string? remoteUrl = null,
        CancellationToken ct = default)
    {
        var target = update ?? PendingUpdate;
        if (target == null)
        {
            target = await CheckForUpdateAsync(remoteUrl, ct).ConfigureAwait(false);
            if (target == null)
                return ActiveConfig;
        }

        if (!TryValidateConfigJson(target.RawJson, _allowLoopbackForTesting, out var validated, out var err) || validated == null)
            throw new InvalidOperationException($"Refused to apply invalid provider update: {err}");

        if (CompareSemVer(validated.Version, _builtInConfig.Version) < 0)
            throw new InvalidOperationException($"Refused downgrade to v{validated.Version} (built-in is v{_builtInConfig.Version}).");

        var tmpPath = CacheFilePath + $".tmp.{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(tmpPath, target.RawJson, ct).ConfigureAwait(false);
        File.Move(tmpPath, CacheFilePath, overwrite: true);

        lock (_sync)
        {
            _activeConfig = validated;
            _activeSource = ProviderConfigSource.Downloaded;
            _pendingUpdate = null;
        }

        ConfigReloaded?.Invoke(validated, ProviderConfigSource.Downloaded);
        return validated;
    }

    public void DismissPendingUpdate()
    {
        lock (_sync)
        {
            _pendingUpdate = null;
        }
    }

    public ProvidersConfig ResetToBuiltIn()
    {
        try
        {
            if (File.Exists(CacheFilePath))
                File.Delete(CacheFilePath);
        }
        catch
        {
            // Ignore file delete race
        }

        lock (_sync)
        {
            _activeConfig = _builtInConfig;
            _activeSource = ProviderConfigSource.BuiltIn;
            _pendingUpdate = null;
        }

        ConfigReloaded?.Invoke(_builtInConfig, ProviderConfigSource.BuiltIn);
        return _builtInConfig;
    }

    // ─── SemVer & Security Validation ────────────────────────────────────────

    public static bool TryParseSemVer(string? version, out (int Major, int Minor, int Patch, string PreRelease) parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(version)) return false;
        var v = version.Trim();
        if (v.StartsWith('v') || v.StartsWith('V'))
            v = v[1..];

        var dash = v.IndexOf('-');
        var core = dash >= 0 ? v[..dash] : v;
        var pre = dash >= 0 ? v[(dash + 1)..] : string.Empty;

        var parts = core.Split('.');
        if (parts.Length is < 2 or > 3) return false;
        if (!int.TryParse(parts[0], out var major) || major < 0) return false;
        if (!int.TryParse(parts[1], out var minor) || minor < 0) return false;
        var patch = 0;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;

        parsed = (major, minor, patch, pre);
        return true;
    }

    public static int CompareSemVer(string? a, string? b)
    {
        if (!TryParseSemVer(a, out var va)) return -1;
        if (!TryParseSemVer(b, out var vb)) return 1;

        var c = va.Major.CompareTo(vb.Major);
        if (c != 0) return c;
        c = va.Minor.CompareTo(vb.Minor);
        if (c != 0) return c;
        c = va.Patch.CompareTo(vb.Patch);
        if (c != 0) return c;

        // Release (empty pre) > Pre-release
        if (string.IsNullOrEmpty(va.PreRelease) && !string.IsNullOrEmpty(vb.PreRelease)) return 1;
        if (!string.IsNullOrEmpty(va.PreRelease) && string.IsNullOrEmpty(vb.PreRelease)) return -1;
        return string.Compare(va.PreRelease, vb.PreRelease, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedRemoteConfigUrl(string? url, bool allowLoopbackForTesting, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            error = "Remote provider config URL is malformed.";
            return false;
        }

        if (!allowLoopbackForTesting)
        {
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "Remote provider config URL must use HTTPS.";
                return false;
            }
            if (IsPrivateOrLoopbackHost(uri.Host))
            {
                error = $"Remote provider config host '{uri.Host}' is not permitted.";
                return false;
            }
        }
        else if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Unsupported URL scheme.";
            return false;
        }

        return true;
    }

    public static bool IsPrivateOrLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        var h = host.Trim().Trim('[', ']').ToLowerInvariant();
        if (h == "localhost" || h.EndsWith(".local", StringComparison.Ordinal) || h.EndsWith(".internal", StringComparison.Ordinal))
            return true;

        if (IPAddress.TryParse(h, out var ip))
            return IsPrivateOrLoopbackAddress(ip);

        return false;
    }

    public static bool IsPrivateOrLoopbackAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip)) return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 127) return true;
            if (b[0] == 0) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true; // 100.64.0.0/10 CGNAT
            if (b[0] >= 224) return true; // multicast / reserved / broadcast
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xfe) == 0xfc) return true; // fc00::/7 unique local
        }

        return false;
    }

    public static bool TryValidateConfigJson(
        string? json,
        bool allowLoopbackForTesting,
        out ProvidersConfig? config,
        out string? error)
    {
        config = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Config payload is empty.";
            return false;
        }

        ProvidersConfig? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ProvidersConfig>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            error = $"JSON parse failure: {ex.Message}";
            return false;
        }

        if (parsed == null)
        {
            error = "Config deserialized to null.";
            return false;
        }

        if (parsed.SchemaVersion != SupportedSchemaVersion)
        {
            error = $"Unsupported schemaVersion {parsed.SchemaVersion} (expected {SupportedSchemaVersion}).";
            return false;
        }

        if (!TryParseSemVer(parsed.Version, out _))
        {
            error = $"Invalid SemVer version '{parsed.Version}'.";
            return false;
        }

        if (parsed.DefaultTrackers == null || parsed.DefaultTrackers.Count == 0)
        {
            error = "defaultTrackers must contain at least one tracker.";
            return false;
        }

        if (parsed.AllowedMagnetHosts == null || parsed.AllowedMagnetHosts.Count == 0)
        {
            error = "allowedMagnetHosts must not be empty.";
            return false;
        }

        foreach (var host in parsed.AllowedMagnetHosts)
        {
            if (string.IsNullOrWhiteSpace(host) || (!allowLoopbackForTesting && IsPrivateOrLoopbackHost(host)))
            {
                error = $"Disallowed magnet host '{host}'.";
                return false;
            }
        }

        if (parsed.MagnetResolver == null ||
            string.IsNullOrWhiteSpace(parsed.MagnetResolver.DirectMagnetSelector) ||
            string.IsNullOrWhiteSpace(parsed.MagnetResolver.RawMagnetRegex))
        {
            error = "magnetResolver selectors/regex are required.";
            return false;
        }

        if (!TryCompileRegex(parsed.MagnetResolver.RawMagnetRegex, out var regexErr))
        {
            error = $"Invalid magnetResolver.rawMagnetRegex: {regexErr}";
            return false;
        }

        if (parsed.Providers == null || parsed.Providers.Count == 0)
        {
            error = "providers list must contain at least one provider.";
            return false;
        }

        foreach (var p in parsed.Providers)
        {
            if (string.IsNullOrWhiteSpace(p.Name))
            {
                error = "Provider name cannot be empty.";
                return false;
            }

            if (!IsAllowedRemoteConfigUrl(p.BaseUrl, allowLoopbackForTesting, out var baseErr))
            {
                error = $"Provider '{p.Name}' baseUrl invalid: {baseErr}";
                return false;
            }

            if (string.Equals(p.Type, "json", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(p.UrlTemplate))
                {
                    error = $"JSON provider '{p.Name}' requires urlTemplate.";
                    return false;
                }
                var sampleUrl = p.UrlTemplate.Replace("{{query}}", "test");
                if (!IsAllowedRemoteConfigUrl(sampleUrl, allowLoopbackForTesting, out var uErr))
                {
                    error = $"JSON provider '{p.Name}' urlTemplate invalid: {uErr}";
                    return false;
                }
                if (p.JsonFields == null)
                {
                    error = $"JSON provider '{p.Name}' requires jsonFields.";
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(p.JsonFields.SizeBytesRegexFromMagnet) &&
                    !TryCompileRegex(p.JsonFields.SizeBytesRegexFromMagnet, out var rxErr))
                {
                    error = $"JSON provider '{p.Name}' invalid regex: {rxErr}";
                    return false;
                }
            }
            else if (string.Equals(p.Type, "html", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(p.RowSelector) || p.HtmlFields?.Title == null)
                {
                    error = $"HTML provider '{p.Name}' requires rowSelector and htmlFields.title.";
                    return false;
                }
                var mirrors = p.Mirrors is { Count: > 0 } ? p.Mirrors : [p.BaseUrl];
                foreach (var m in mirrors)
                {
                    if (!IsAllowedRemoteConfigUrl(m, allowLoopbackForTesting, out var mErr))
                    {
                        error = $"HTML provider '{p.Name}' mirror invalid: {mErr}";
                        return false;
                    }
                }
                foreach (var rule in EnumerateHtmlRules(p.HtmlFields))
                {
                    if (!string.IsNullOrWhiteSpace(rule.Regex) && !TryCompileRegex(rule.Regex, out var rxErr))
                    {
                        error = $"HTML provider '{p.Name}' invalid field regex: {rxErr}";
                        return false;
                    }
                }
            }
            else if (string.Equals(p.Type, "stremio", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(p.MovieUrlTemplate) && string.IsNullOrWhiteSpace(p.SeriesUrlTemplate))
                {
                    error = $"Stremio provider '{p.Name}' requires movieUrlTemplate or seriesUrlTemplate.";
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(p.MovieUrlTemplate))
                {
                    var sample = p.MovieUrlTemplate.Replace("{{imdbId}}", "tt1375666");
                    if (!IsAllowedRemoteConfigUrl(sample, allowLoopbackForTesting, out var mErr))
                    {
                        error = $"Stremio provider '{p.Name}' movieUrlTemplate invalid: {mErr}";
                        return false;
                    }
                }
                if (!string.IsNullOrWhiteSpace(p.SeriesUrlTemplate))
                {
                    var sample = p.SeriesUrlTemplate.Replace("{{imdbId}}", "tt0944947");
                    if (!IsAllowedRemoteConfigUrl(sample, allowLoopbackForTesting, out var sErr))
                    {
                        error = $"Stremio provider '{p.Name}' seriesUrlTemplate invalid: {sErr}";
                        return false;
                    }
                }
            }
            else
            {
                error = $"Provider '{p.Name}' has unsupported type '{p.Type}'.";
                return false;
            }
        }

        config = parsed;
        return true;
    }

    private static IEnumerable<HtmlFieldRule> EnumerateHtmlRules(HtmlFieldMap map)
    {
        if (map.Title != null) yield return map.Title;
        if (map.Desc != null) yield return map.Desc;
        if (map.Link != null) yield return map.Link;
        if (map.Magnet != null) yield return map.Magnet;
        if (map.InfoHash != null) yield return map.InfoHash;
        if (map.Seeds != null) yield return map.Seeds;
        if (map.Peers != null) yield return map.Peers;
        if (map.Time != null) yield return map.Time;
        if (map.Size != null) yield return map.Size;
    }

    private static bool TryCompileRegex(string pattern, out string? error)
    {
        error = null;
        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
