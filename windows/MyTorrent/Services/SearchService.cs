using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using MyTorrent.Models;

namespace MyTorrent.Services;

public sealed partial class SearchService
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromMilliseconds(6000);
    private static readonly TimeSpan MediaTimeout = TimeSpan.FromMilliseconds(2600);

    private static readonly string[] LimeTorrentsMirrors = ["https://www.limetorrents.lol", "https://www.limetorrents.info"];
    private static readonly string[] X1337Mirrors = ["https://www.1337x.to", "https://x1337x.cc"];
    private static readonly string[] EztvMirrors = ["https://eztvx.to", "https://eztv.re"];
    private static readonly string[] NyaaMirrors = ["https://nyaa.si"];

    public static readonly string[] DefaultTrackers =
    [
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.demonii.com:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
        "udp://explodie.org:6969/announce",
        "udp://tracker-udp.gbitt.info:80/announce",
        "udp://tracker.bittor.pw:1337/announce",
        "udp://tracker.dler.org:6969/announce",
        "udp://tracker.filemail.com:6969/announce",
        "udp://tracker.qu.ax:6969/announce",
        "http://tracker.opentrackr.org:1337/announce",
        "https://tracker.opentrackr.org:443/announce"
    ];

    public static readonly string[] AllPublicTrackers =
    [
        .. DefaultTrackers,
        "udp://retracker01-msk-virt.corbina.net:80/announce",
        "udp://bittorrent-tracker.e-n-c-r-y-p-t.net:1337/announce",
        "udp://martin-gebhardt.eu:25/announce",
        "udp://leet-tracker.moe:1337/announce",
        "udp://t.overflow.biz:6969/announce",
        "udp://tracker.therarbg.to:6969/announce",
        "http://tracker.mywaifu.best:6969/announce",
        "http://bt1.archive.org:6969/announce",
        "http://bt2.archive.org:6969/announce"
    ];

    private static readonly HashSet<string> AllowedMagnetHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "1337x.to",
        "www.1337x.to",
        "x1337x.cc",
        "www.limetorrents.lol",
        "limetorrents.lol",
        "www.limetorrents.info",
        "limetorrents.info",
        "eztvx.to",
        "eztv.re",
        "nyaa.si",
        "archive.org"
    };

    public static IReadOnlyList<ProviderInfo> Providers { get; } =
    [
        new() { Name = "ThePirateBay", Description = "Public index API with direct magnet links", BaseUrl = "https://apibay.org" },
        new() { Name = "Knaben", Description = "Multi-tracker aggregator with live seeder counts", BaseUrl = "https://api.knaben.org" },
        new() { Name = "TorrentsCSV", Description = "Open-source collaborative torrent index", BaseUrl = "https://torrents-csv.com" },
        new() { Name = "LimeTorrents", Description = "Multi-category public torrent directory", BaseUrl = "https://www.limetorrents.lol" },
        new() { Name = "InternetArchive", Description = "Public-domain software, books, audio, and movies", BaseUrl = "https://archive.org" },
        new() { Name = "Nyaa", Description = "Anime, manga, and open media index", BaseUrl = "https://nyaa.si" },
        new() { Name = "SubsPlease", Description = "Anime releases API with direct magnet links", BaseUrl = "https://subsplease.org" },
        new() { Name = "1337x", Description = "General public torrent index", BaseUrl = "https://www.1337x.to" },
        new() { Name = "EZTV", Description = "TV episodes and series index", BaseUrl = "https://eztvx.to" }
    ];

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

    public static string BuildMagnet(string infoHash, string title)
    {
        var clean = (infoHash ?? string.Empty).Trim();
        var tr = string.Join("&", DefaultTrackers.Select(t => $"tr={Uri.EscapeDataString(t)}"));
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
        return $"{val.ToString(u >= 2 ? "0.00" : "0.0")} {units[u]}";
    }

    public static long ParseSizeToBytes(string? sizeStr)
    {
        if (string.IsNullOrWhiteSpace(sizeStr)) return 0;
        var m = SizeRegex().Match(sizeStr.Trim());
        if (!m.Success) return 0;
        if (!double.TryParse(m.Groups[1].Value.Replace(",", ""), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var num))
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
        return int.TryParse(digits, out var n) ? Math.Max(0, n) : 0;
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

    private static async Task<string> FetchTextAsync(string url, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/json,application/xhtml+xml;q=0.9,*/*;q=0.8");
        using var res = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> FetchJsonAsync(string url, string? postJson, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(postJson != null ? HttpMethod.Post : HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (postJson != null)
            req.Content = new StringContent(postJson, Encoding.UTF8, "application/json");
        using var res = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
    }

    private static async Task<(string BaseUrl, string Html)> FetchHtmlWithMirrorsAsync(
        string[] mirrors,
        string pathAndQuery,
        CancellationToken ct)
    {
        Exception? lastErr = null;
        foreach (var baseUrl in mirrors)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var html = await FetchTextAsync($"{baseUrl}{pathAndQuery}", ProviderTimeout, ct).ConfigureAwait(false);
                return (baseUrl, html);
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
        throw lastErr ?? new HttpRequestException("All provider mirrors failed.");
    }

    // ─── Individual Provider Implementations ─────────────────────────────────

    private static async Task<List<TorrentResult>> SearchThePirateBayAsync(string query, CancellationToken ct)
    {
        var url = $"https://apibay.org/q.php?q={Uri.EscapeDataString(query)}&cat=";
        JsonDocument doc;
        try
        {
            doc = await FetchJsonAsync(url, null, ProviderTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            (ex is OperationCanceledException or TaskCanceledException or TimeoutException))
        {
            // apibay.org can stall on cold DB queries then answer quickly once warmed
            doc = await FetchJsonAsync(url, null, TimeSpan.FromMilliseconds(4500), ct).ConfigureAwait(false);
        }
        using var ownedDoc = doc;
        if (ownedDoc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<TorrentResult>();
        foreach (var el in ownedDoc.RootElement.EnumerateArray())
        {
            var id = GetStr(el, "id");
            var name = GetStr(el, "name");
            var hash = GetStr(el, "info_hash");
            if (id == "0" || string.IsNullOrWhiteSpace(hash) ||
                hash == "0000000000000000000000000000000000000000" ||
                name == "No results returned")
                continue;

            var bytes = long.TryParse(GetStr(el, "size"), out var sz) ? sz : 0;
            var added = long.TryParse(GetStr(el, "added"), out var ep) ? ep : 0;

            list.Add(new TorrentResult
            {
                Id = $"tpb-{id}",
                Title = name,
                Provider = "ThePirateBay",
                Size = HumanizeSize(bytes),
                SizeBytes = bytes,
                Seeds = ParseIntSafe(GetStr(el, "seeders")),
                Peers = ParseIntSafe(GetStr(el, "leechers")),
                Time = FormatEpoch(added),
                Magnet = BuildMagnet(hash, name),
                Desc = $"https://thepiratebay.org/description.php?id={id}"
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchKnabenAsync(string query, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            query,
            size = 35,
            order_by = "seeders",
            order_direction = "desc",
            hide_unsafe = true
        });
        using var doc = await FetchJsonAsync("https://api.knaben.org/v1", payload, ProviderTimeout, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<TorrentResult>();
        foreach (var h in hits.EnumerateArray())
        {
            var title = GetStr(h, "title");
            var magnet = GetStr(h, "magnetUrl");
            var hash = GetStr(h, "hash");
            if (string.IsNullOrWhiteSpace(title) || (string.IsNullOrWhiteSpace(magnet) && string.IsNullOrWhiteSpace(hash)))
                continue;

            var bytes = GetLong(h, "bytes");
            var date = GetStr(h, "date");
            list.Add(new TorrentResult
            {
                Id = $"knaben-{GetStr(h, "id")}",
                Title = title,
                Provider = "Knaben",
                Size = HumanizeSize(bytes),
                SizeBytes = bytes,
                Seeds = (int)GetLong(h, "seeders"),
                Peers = (int)GetLong(h, "peers"),
                Time = date.Length >= 10 ? date[..10] : date,
                Magnet = !string.IsNullOrWhiteSpace(magnet) ? magnet : BuildMagnet(hash, title),
                Desc = NullIfEmpty(GetStr(h, "details"))
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchTorrentsCsvAsync(string query, CancellationToken ct)
    {
        var url = $"https://torrents-csv.com/service/search?q={Uri.EscapeDataString(query)}&size=35";
        using var doc = await FetchJsonAsync(url, null, ProviderTimeout, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("torrents", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<TorrentResult>();
        var idx = 0;
        foreach (var t in arr.EnumerateArray())
        {
            idx++;
            var hash = GetStr(t, "infohash");
            var name = GetStr(t, "name");
            if (string.IsNullOrWhiteSpace(hash) || string.IsNullOrWhiteSpace(name)) continue;

            var bytes = GetLong(t, "size_bytes");
            var idPart = GetStr(t, "id");
            if (string.IsNullOrEmpty(idPart)) idPart = idx.ToString();
            var shortHash = hash.Length >= 8 ? hash[..8] : hash;

            list.Add(new TorrentResult
            {
                Id = $"tcsv-{idPart}-{shortHash}",
                Title = name,
                Provider = "TorrentsCSV",
                Size = HumanizeSize(bytes),
                SizeBytes = bytes,
                Seeds = (int)GetLong(t, "seeders"),
                Peers = (int)GetLong(t, "leechers"),
                Time = FormatEpoch(GetLong(t, "created_unix")),
                Magnet = BuildMagnet(hash, name)
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchInternetArchiveAsync(string query, CancellationToken ct)
    {
        var expr = $"({query}) AND format:\"Archive BitTorrent\"";
        var url =
            $"https://archive.org/advancedsearch.php?q={Uri.EscapeDataString(expr)}" +
            "&fl%5B%5D=identifier,title,item_size,btih,downloads,publicdate&sort%5B%5D=downloads+desc&rows=20&output=json";

        using var doc = await FetchJsonAsync(url, null, ProviderTimeout, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("response", out var resp) ||
            !resp.TryGetProperty("docs", out var docs) ||
            docs.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<TorrentResult>();
        foreach (var d in docs.EnumerateArray())
        {
            var identifier = GetStr(d, "identifier");
            var btih = GetStr(d, "btih");
            if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(btih)) continue;

            var title = identifier;
            if (d.TryGetProperty("title", out var titleEl))
            {
                if (titleEl.ValueKind == JsonValueKind.String) title = titleEl.GetString() ?? identifier;
                else if (titleEl.ValueKind == JsonValueKind.Array && titleEl.GetArrayLength() > 0)
                    title = titleEl[0].GetString() ?? identifier;
            }

            var bytes = GetLong(d, "item_size");
            var pub = GetStr(d, "publicdate");

            list.Add(new TorrentResult
            {
                Id = $"ia-{identifier}",
                Title = title,
                Provider = "InternetArchive",
                Size = HumanizeSize(bytes),
                SizeBytes = bytes,
                Seeds = 0,
                Peers = 0,
                HasUnknownSeeds = true,
                Time = pub.Length >= 10 ? pub[..10] : pub,
                Magnet = BuildMagnet(btih, title),
                Desc = $"https://archive.org/details/{identifier}"
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchLimeTorrentsAsync(string query, CancellationToken ct)
    {
        var (baseUrl, html) = await FetchHtmlWithMirrorsAsync(
            LimeTorrentsMirrors,
            $"/search/all/{Uri.EscapeDataString(query)}/seeds/1/",
            ct).ConfigureAwait(false);

        var htmlDoc = new HtmlDocument();
        htmlDoc.LoadHtml(html);
        var rows = htmlDoc.DocumentNode.SelectNodes("//table[contains(@class,'table2')]//tr");
        if (rows == null) return [];

        var list = new List<TorrentResult>();
        for (var i = 1; i < rows.Count; i++)
        {
            var row = rows[i];
            var nameLink = row.SelectSingleNode(".//div[contains(@class,'tt-name')]/a[2]");
            if (nameLink == null) continue;
            var title = WebUtility.HtmlDecode(nameLink.InnerText).Trim();
            var href = nameLink.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(href)) continue;

            var desc = href.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? href : $"{baseUrl}{href}";
            var dlHref = row.SelectSingleNode(".//a[contains(@class,'csprite_dl14')]")?.GetAttributeValue("href", "");
            var seeds = ParseIntSafe(row.SelectSingleNode(".//*[contains(@class,'tdseed')]")?.InnerText);
            var peers = ParseIntSafe(row.SelectSingleNode(".//*[contains(@class,'tdleech')]")?.InnerText);
            var normals = row.SelectNodes(".//td[contains(@class,'tdnormal')]");
            var rawTime = normals is { Count: > 0 } ? WebUtility.HtmlDecode(normals[0].InnerText).Trim() : "";
            var time = rawTime.Split(" - ")[0].Trim();
            var size = normals is { Count: > 1 } ? WebUtility.HtmlDecode(normals[1].InnerText).Trim() : "N/A";
            if (string.IsNullOrWhiteSpace(size)) size = "N/A";

            string? magnet = null;
            if (!string.IsNullOrWhiteSpace(dlHref))
            {
                var hm = InfoHashTorrentRegex().Match(dlHref);
                if (hm.Success) magnet = BuildMagnet(hm.Groups[1].Value, title);
            }

            var shortTitle = title.Length > 12 ? title[..12] : title;
            list.Add(new TorrentResult
            {
                Id = $"lime-{i}-{shortTitle}",
                Title = title,
                Provider = "LimeTorrents",
                Size = size,
                SizeBytes = ParseSizeToBytes(size),
                Seeds = seeds,
                Peers = peers,
                Time = time,
                Magnet = magnet,
                Desc = desc
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchNyaaAsync(string query, CancellationToken ct)
    {
        var (baseUrl, html) = await FetchHtmlWithMirrorsAsync(
            NyaaMirrors,
            $"/?f=0&c=0_0&q={Uri.EscapeDataString(query)}&s=seeders&o=desc",
            ct).ConfigureAwait(false);

        var htmlDoc = new HtmlDocument();
        htmlDoc.LoadHtml(html);
        var rows = htmlDoc.DocumentNode.SelectNodes("//table[contains(@class,'torrent-list')]/tbody/tr");
        if (rows == null) return [];

        var list = new List<TorrentResult>();
        var idx = 0;
        foreach (var row in rows)
        {
            idx++;
            var links = row.SelectNodes("./td[2]/a[not(contains(@class,'comments'))]");
            var titleNode = links is { Count: > 0 } ? links[^1] : null;
            if (titleNode == null) continue;
            var title = WebUtility.HtmlDecode(titleNode.InnerText).Trim();
            if (string.IsNullOrWhiteSpace(title)) continue;

            var href = titleNode.GetAttributeValue("href", "");
            var magnet = row.SelectSingleNode(".//a[starts-with(@href,'magnet:')]")?.GetAttributeValue("href", "");
            var size = WebUtility.HtmlDecode(row.SelectSingleNode("./td[4]")?.InnerText ?? "N/A").Trim();
            var rawTime = WebUtility.HtmlDecode(row.SelectSingleNode("./td[5]")?.InnerText ?? "").Trim();
            var time = rawTime.Length >= 10 ? rawTime[..10] : rawTime;
            var seeds = ParseIntSafe(row.SelectSingleNode("./td[6]")?.InnerText);
            var peers = ParseIntSafe(row.SelectSingleNode("./td[7]")?.InnerText);
            var desc = string.IsNullOrWhiteSpace(href) ? null : (href.StartsWith("http") ? href : $"{baseUrl}{href}");
            var shortTitle = title.Length > 12 ? title[..12] : title;

            list.Add(new TorrentResult
            {
                Id = $"nyaa-{idx}-{shortTitle}",
                Title = title,
                Provider = "Nyaa",
                Size = string.IsNullOrWhiteSpace(size) ? "N/A" : size,
                SizeBytes = ParseSizeToBytes(size),
                Seeds = seeds,
                Peers = peers,
                Time = time,
                Magnet = NullIfEmpty(magnet),
                Desc = desc
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchSubsPleaseAsync(string query, CancellationToken ct)
    {
        var url = $"https://subsplease.org/api/?f=search&tz=UTC&s={Uri.EscapeDataString(query)}";
        using var doc = await FetchJsonAsync(url, null, ProviderTimeout, ct).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];

        var list = new List<TorrentResult>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var item = prop.Value;
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("downloads", out var dls) || dls.ValueKind != JsonValueKind.Array) continue;

            var releaseDate = GetStr(item, "release_date");
            var page = GetStr(item, "page");
            var dateStr = DateTimeOffset.TryParse(releaseDate, out var dt) ? dt.UtcDateTime.ToString("yyyy-MM-dd") : "";

            foreach (var dl in dls.EnumerateArray())
            {
                var magnet = GetStr(dl, "magnet");
                var res = GetStr(dl, "res");
                if (string.IsNullOrWhiteSpace(magnet)) continue;

                long bytes = 0;
                var m = XlSizeRegex().Match(magnet);
                if (m.Success && long.TryParse(m.Groups[1].Value, out var xl)) bytes = xl;

                list.Add(new TorrentResult
                {
                    Id = $"sp-{prop.Name}-{res}",
                    Title = $"[SubsPlease] {prop.Name} ({res}p)",
                    Provider = "SubsPlease",
                    Size = HumanizeSize(bytes),
                    SizeBytes = bytes,
                    Seeds = 0,
                    Peers = 0,
                    HasUnknownSeeds = true,
                    Time = dateStr,
                    Magnet = magnet,
                    Desc = string.IsNullOrWhiteSpace(page) ? null : $"https://subsplease.org/shows/{page}"
                });
            }
        }
        return list;
    }

    private static async Task<List<TorrentResult>> Search1337xAsync(string query, CancellationToken ct)
    {
        var (baseUrl, html) = await FetchHtmlWithMirrorsAsync(
            X1337Mirrors,
            $"/search/{Uri.EscapeDataString(query)}/1/",
            ct).ConfigureAwait(false);

        var htmlDoc = new HtmlDocument();
        htmlDoc.LoadHtml(html);
        var rows = htmlDoc.DocumentNode.SelectNodes("//tbody/tr");
        if (rows == null) return [];

        var list = new List<TorrentResult>();
        var idx = 0;
        foreach (var row in rows)
        {
            idx++;
            var link = row.SelectSingleNode(".//td[contains(@class,'name')]/a[2]");
            if (link == null) continue;
            var title = WebUtility.HtmlDecode(link.InnerText).Trim();
            var href = link.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(href)) continue;

            var desc = href.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? href : $"{baseUrl}{href}";
            var seeds = ParseIntSafe(row.SelectSingleNode(".//*[contains(@class,'seeds')]")?.InnerText);
            var peers = ParseIntSafe(row.SelectSingleNode(".//*[contains(@class,'leeches')]")?.InnerText);
            var time = WebUtility.HtmlDecode(row.SelectSingleNode(".//*[contains(@class,'coll-date')]")?.InnerText ?? "").Trim();

            var sizeNode = row.SelectSingleNode(".//*[contains(@class,'size')]");
            var sizeText = "N/A";
            if (sizeNode != null)
            {
                var cloned = sizeNode.Clone();
                var spans = cloned.SelectNodes(".//span");
                if (spans != null)
                {
                    foreach (var sp in spans) sp.Remove();
                }
                var t = WebUtility.HtmlDecode(cloned.InnerText).Trim();
                if (!string.IsNullOrWhiteSpace(t)) sizeText = t;
            }

            var shortHref = href.Length >= 12 ? href[^12..] : href;
            list.Add(new TorrentResult
            {
                Id = $"1337x-{idx}-{shortHref}",
                Title = title,
                Provider = "1337x",
                Size = sizeText,
                SizeBytes = ParseSizeToBytes(sizeText),
                Seeds = seeds,
                Peers = peers,
                Time = time,
                Desc = desc
            });
        }
        return list;
    }

    private static async Task<List<TorrentResult>> SearchEztvAsync(string query, CancellationToken ct)
    {
        var slug = Uri.EscapeDataString(MultiSpaceRegex().Replace(query.Trim(), "-"));
        var (baseUrl, html) = await FetchHtmlWithMirrorsAsync(
            EztvMirrors,
            $"/search/{slug}",
            ct).ConfigureAwait(false);

        var htmlDoc = new HtmlDocument();
        htmlDoc.LoadHtml(html);
        var rows = htmlDoc.DocumentNode.SelectNodes("//tr[contains(@class,'forum_header_border')]");
        if (rows == null) return [];

        var list = new List<TorrentResult>();
        var idx = 0;
        foreach (var row in rows)
        {
            idx++;
            var epLink = row.SelectSingleNode(".//a[contains(@class,'epinfo')]");
            if (epLink == null) continue;
            var title = WebUtility.HtmlDecode(epLink.InnerText).Trim();
            if (string.IsNullOrWhiteSpace(title)) continue;

            var magnet = row.SelectSingleNode(".//a[contains(@class,'magnet')]")?.GetAttributeValue("href", "");
            var href = epLink.GetAttributeValue("href", "");
            var desc = string.IsNullOrWhiteSpace(href) ? null : (href.StartsWith("http") ? href : $"{baseUrl}{href}");
            var cells = row.SelectNodes("./td[contains(@class,'forum_thread_post')]");
            var size = cells is { Count: > 3 } ? WebUtility.HtmlDecode(cells[3].InnerText).Trim() : "N/A";
            var time = cells is { Count: > 4 } ? WebUtility.HtmlDecode(cells[4].InnerText).Trim() : "";
            var seeds = ParseIntSafe(row.SelectSingleNode(".//td[contains(@class,'forum_thread_post_end')]")?.InnerText);
            var shortTitle = title.Length > 12 ? title[..12] : title;

            list.Add(new TorrentResult
            {
                Id = $"eztv-{idx}-{shortTitle}",
                Title = title,
                Provider = "EZTV",
                Size = string.IsNullOrWhiteSpace(size) ? "N/A" : size,
                SizeBytes = ParseSizeToBytes(size),
                Seeds = seeds,
                Peers = 0,
                Time = time,
                Magnet = NullIfEmpty(magnet),
                Desc = desc
            });
        }
        return list;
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

    private static async Task<PrefetchedMedia?> PrefetchMediaAsync(string rawQuery, CancellationToken ct)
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

    private static async Task<CatalogCandidate?> TryFetchTopCandidateAsync(string url, string type, string fallbackName, CancellationToken ct)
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

    private static async Task<MediaMetadata?> FetchFullCinemetaAsync(CatalogCandidate candidate, CancellationToken ct)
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
                ImdbId = NullIfEmpty(GetStr(m, "imdb_id")) ?? candidate.Id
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

    private static async Task<MediaMetadata?> FetchTvMazeFallbackAsync(string query, CancellationToken ct)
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

    private static async Task<MediaMetadata?> ResolveMatchedMediaAsync(PrefetchedMedia? prefetched, List<TorrentResult> results, CancellationToken ct)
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

    public static void ApplySpeedEstimate(TorrentResult item)
    {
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
            return sortedBySeeds.Take(60).ToList();

        var matched = new List<TorrentResult>();
        var rest = new List<TorrentResult>();
        foreach (var item in sortedBySeeds)
        {
            if (IsTorrentMatchingMedia(item.Title, media))
            {
                item.IsExactMatch = true;
                matched.Add(item);
            }
            else
            {
                item.IsExactMatch = false;
                rest.Add(item);
            }
        }

        matched.Sort((a, b) => b.Seeds.CompareTo(a.Seeds));
        rest.Sort((a, b) => b.Seeds.CompareTo(a.Seeds));

        var topMatched = matched.Take(45).ToList();
        var remaining = Math.Max(20, 70 - topMatched.Count);
        topMatched.AddRange(rest.Take(remaining));
        return topMatched;
    }

    // ─── Unified Search & Magnet Resolution ──────────────────────────────────

    public async Task<SearchResponse> SearchAllAsync(string rawQuery, CancellationToken ct = default)
    {
        var query = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Search query cannot be empty.");

        var sw = Stopwatch.StartNew();
        var mediaTask = PrefetchMediaAsync(query, ct);

        var runners = new Dictionary<string, Func<string, CancellationToken, Task<List<TorrentResult>>>>
        {
            ["ThePirateBay"] = SearchThePirateBayAsync,
            ["Knaben"] = SearchKnabenAsync,
            ["TorrentsCSV"] = SearchTorrentsCsvAsync,
            ["LimeTorrents"] = SearchLimeTorrentsAsync,
            ["InternetArchive"] = SearchInternetArchiveAsync,
            ["Nyaa"] = SearchNyaaAsync,
            ["SubsPlease"] = SearchSubsPleaseAsync,
            ["1337x"] = Search1337xAsync,
            ["EZTV"] = SearchEztvAsync
        };

        var providerTasks = Providers.Select(async info =>
        {
            var pSw = Stopwatch.StartNew();
            try
            {
                var items = await runners[info.Name](query, ct).ConfigureAwait(false);
                pSw.Stop();
                return (
                    Stat: new ProviderStat
                    {
                        Name = info.Name,
                        Status = items.Count > 0 ? "ok" : "empty",
                        Count = items.Count,
                        DurationMs = pSw.ElapsedMilliseconds
                    },
                    Items: items
                );
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                pSw.Stop();
                return (
                    Stat: new ProviderStat { Name = info.Name, Status = "timeout", Count = 0, DurationMs = pSw.ElapsedMilliseconds, Error = "Timed out" },
                    Items: new List<TorrentResult>()
                );
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                pSw.Stop();
                var (status, detail) = ClassifyProviderFailure(ex);
                return (
                    Stat: new ProviderStat
                    {
                        Name = info.Name,
                        Status = status,
                        Count = 0,
                        DurationMs = pSw.ElapsedMilliseconds,
                        Error = detail
                    },
                    Items: new List<TorrentResult>()
                );
            }
        }).ToArray();

        var settled = await Task.WhenAll(providerTasks).ConfigureAwait(false);
        var prefetched = await mediaTask.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var providerStats = settled.Select(s => s.Stat).ToList();
        var rawResults = settled.SelectMany(s => s.Items).ToList();
        var sortedBySeeds = rawResults.OrderByDescending(r => r.Seeds).ToList();

        var media = await ResolveMatchedMediaAsync(prefetched, sortedBySeeds, ct).ConfigureAwait(false);
        var results = PartitionAndSortResults(sortedBySeeds, media);

        sw.Stop();
        return new SearchResponse
        {
            Query = query,
            TotalRawHits = rawResults.Count,
            Results = results,
            ProviderStats = providerStats,
            Media = media,
            DurationMs = sw.ElapsedMilliseconds
        };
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
        if (!Uri.TryCreate(descUrl, UriKind.Absolute, out var parsed))
            throw new ArgumentException("Invalid torrent detail URL.");
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Unsupported URL protocol.");
        if (!AllowedMagnetHosts.Contains(parsed.Host))
            throw new InvalidOperationException($"Host \"{parsed.Host}\" is not an allowlisted torrent provider.");

        var html = await FetchTextAsync(parsed.ToString(), TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        var htmlDoc = new HtmlDocument();
        htmlDoc.LoadHtml(html);

        var direct = htmlDoc.DocumentNode.SelectSingleNode("//a[starts-with(@href,'magnet:?xt=urn:btih:')]")?.GetAttributeValue("href", "");
        if (!string.IsNullOrWhiteSpace(direct)) return WebUtility.HtmlDecode(direct);

        var hashSpan = htmlDoc.DocumentNode.SelectSingleNode("//*[contains(@class,'infohash-box')]//span")?.InnerText?.Trim();
        if (!string.IsNullOrWhiteSpace(hashSpan) && HexHashRegex().IsMatch(hashSpan))
            return BuildMagnet(hashSpan, string.IsNullOrWhiteSpace(title) ? "MyTorrent" : title);

        var rawMatch = RawMagnetRegex().Match(html);
        if (rawMatch.Success) return WebUtility.HtmlDecode(rawMatch.Value);

        throw new InvalidOperationException("Could not locate magnet link on provider page.");
    }

    // ─── JSON & Regex Helpers ────────────────────────────────────────────────

    private static string GetStr(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty
        };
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

    [GeneratedRegex(@"^([\d.,]+)\s*(b|kb|kib|mb|mib|gb|gib|tb|tib)?", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"/([A-Fa-f0-9]{40})\.torrent", RegexOptions.IgnoreCase)]
    private static partial Regex InfoHashTorrentRegex();

    [GeneratedRegex(@"[?&]xl=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex XlSizeRegex();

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

    [GeneratedRegex(@"\b(ubuntu|debian|archlinux|fedora|mint|kali|linux|iso|windows\s*\d*|macos|apk|exe|dmg|msi|software|installer|firmware|driver|blender|libreoffice|gimp|ebook|pdf|epub)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonMediaQueryRegex();

    [GeneratedRegex(@"\b(soundtrack|ost|score|audiobook|discography|flac|mp3)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonVideoMediaRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"^[A-Fa-f0-9]{40}$")]
    private static partial Regex HexHashRegex();

    [GeneratedRegex(@"magnet:\?xt=urn:btih:[A-Za-z0-9]{32,40}[^""'\s<>]*", RegexOptions.IgnoreCase)]
    private static partial Regex RawMagnetRegex();
}
