using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyTorrent.Models;

public enum ProviderConfigSource
{
    BuiltIn,
    Downloaded
}

public sealed record ProviderUpdateInfo(
    string CurrentVersion,
    string AvailableVersion,
    string ReleaseNotes,
    string RemoteUrl,
    string RawJson);

public sealed class ProvidersConfig
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("updatedAt")]
    public string? UpdatedAt { get; set; }

    [JsonPropertyName("releaseNotes")]
    public string? ReleaseNotes { get; set; }

    [JsonPropertyName("defaultRemoteUrl")]
    public string? DefaultRemoteUrl { get; set; }

    [JsonPropertyName("fallbackRemoteUrl")]
    public string? FallbackRemoteUrl { get; set; }

    [JsonPropertyName("defaultTrackers")]
    public List<string> DefaultTrackers { get; set; } = new();

    [JsonPropertyName("extraPublicTrackers")]
    public List<string> ExtraPublicTrackers { get; set; } = new();

    [JsonPropertyName("allowedMagnetHosts")]
    public List<string> AllowedMagnetHosts { get; set; } = new();

    [JsonPropertyName("magnetResolver")]
    public MagnetResolverConfig? MagnetResolver { get; set; }

    [JsonPropertyName("providers")]
    public List<ProviderDefinition> Providers { get; set; } = new();
}

public sealed class MagnetResolverConfig
{
    [JsonPropertyName("directMagnetSelector")]
    public string DirectMagnetSelector { get; set; } = string.Empty;

    [JsonPropertyName("infoHashSelector")]
    public string? InfoHashSelector { get; set; }

    [JsonPropertyName("rawMagnetRegex")]
    public string RawMagnetRegex { get; set; } = string.Empty;
}

public sealed class ProviderDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("baseUrl")]
    public string BaseUrl { get; set; } = string.Empty;

    [JsonPropertyName("supportsDirectMagnet")]
    public bool SupportsDirectMagnet { get; set; } = true;

    [JsonPropertyName("type")]
    public string Type { get; set; } = "json"; // json | html | stremio

    [JsonPropertyName("idPrefix")]
    public string? IdPrefix { get; set; }

    [JsonPropertyName("hasUnknownSeeds")]
    public bool HasUnknownSeeds { get; set; }

    [JsonPropertyName("queryMode")]
    public string? QueryMode { get; set; } // default | slug

    [JsonPropertyName("queryTransform")]
    public string? QueryTransform { get; set; }

    [JsonPropertyName("method")]
    public string? Method { get; set; } // GET | POST

    [JsonPropertyName("urlTemplate")]
    public string? UrlTemplate { get; set; }

    [JsonPropertyName("movieUrlTemplate")]
    public string? MovieUrlTemplate { get; set; }

    [JsonPropertyName("seriesUrlTemplate")]
    public string? SeriesUrlTemplate { get; set; }

    [JsonPropertyName("bodyTemplate")]
    public JsonElement? BodyTemplate { get; set; }

    [JsonPropertyName("retryOnTimeoutMs")]
    public int? RetryOnTimeoutMs { get; set; }

    [JsonPropertyName("rootKind")]
    public string? RootKind { get; set; } // array | objectMap

    [JsonPropertyName("itemsPath")]
    public string? ItemsPath { get; set; }

    [JsonPropertyName("expandArray")]
    public string? ExpandArray { get; set; }

    [JsonPropertyName("skipWhen")]
    public List<JsonSkipRule>? SkipWhen { get; set; }

    [JsonPropertyName("jsonFields")]
    public JsonFieldMap? JsonFields { get; set; }

    [JsonPropertyName("mirrors")]
    public List<string>? Mirrors { get; set; }

    [JsonPropertyName("pathTemplate")]
    public string? PathTemplate { get; set; }

    [JsonPropertyName("rowSelector")]
    public string? RowSelector { get; set; }

    [JsonPropertyName("skipRows")]
    public int SkipRows { get; set; }

    [JsonPropertyName("htmlFields")]
    public HtmlFieldMap? HtmlFields { get; set; }
}

public sealed class JsonSkipRule
{
    [JsonPropertyName("field")]
    public string Field { get; set; } = string.Empty;

    [JsonPropertyName("equals")]
    public string EqualsValue { get; set; } = string.Empty;
}

public sealed class JsonFieldMap
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("idTemplate")]
    public string? IdTemplate { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("titleTemplate")]
    public string? TitleTemplate { get; set; }

    [JsonPropertyName("magnet")]
    public string? Magnet { get; set; }

    [JsonPropertyName("infoHash")]
    public string? InfoHash { get; set; }

    [JsonPropertyName("sizeBytes")]
    public string? SizeBytes { get; set; }

    [JsonPropertyName("sizeBytesRegexFromMagnet")]
    public string? SizeBytesRegexFromMagnet { get; set; }

    [JsonPropertyName("seeds")]
    public string? Seeds { get; set; }

    [JsonPropertyName("peers")]
    public string? Peers { get; set; }

    [JsonPropertyName("time")]
    public string? Time { get; set; }

    [JsonPropertyName("timeFormat")]
    public string? TimeFormat { get; set; } // unix | isoDatePrefix | dateParse | raw

    [JsonPropertyName("desc")]
    public string? Desc { get; set; }

    [JsonPropertyName("descRequiredField")]
    public string? DescRequiredField { get; set; }

    [JsonPropertyName("descTemplate")]
    public string? DescTemplate { get; set; }
}

public sealed class HtmlFieldMap
{
    [JsonPropertyName("title")]
    public HtmlFieldRule? Title { get; set; }

    [JsonPropertyName("desc")]
    public HtmlFieldRule? Desc { get; set; }

    [JsonPropertyName("link")]
    public HtmlFieldRule? Link { get; set; }

    [JsonPropertyName("magnet")]
    public HtmlFieldRule? Magnet { get; set; }

    [JsonPropertyName("infoHash")]
    public HtmlFieldRule? InfoHash { get; set; }

    [JsonPropertyName("seeds")]
    public HtmlFieldRule? Seeds { get; set; }

    [JsonPropertyName("peers")]
    public HtmlFieldRule? Peers { get; set; }

    [JsonPropertyName("time")]
    public HtmlFieldRule? Time { get; set; }

    [JsonPropertyName("size")]
    public HtmlFieldRule? Size { get; set; }
}

public sealed class HtmlFieldRule
{
    [JsonPropertyName("selector")]
    public string Selector { get; set; } = string.Empty;

    [JsonPropertyName("attr")]
    public string? Attr { get; set; }

    [JsonPropertyName("eq")]
    public int? Eq { get; set; }

    [JsonPropertyName("removeSelector")]
    public string? RemoveSelector { get; set; }

    [JsonPropertyName("resolveUrl")]
    public bool ResolveUrl { get; set; }

    [JsonPropertyName("regex")]
    public string? Regex { get; set; }

    [JsonPropertyName("regexGroup")]
    public int? RegexGroup { get; set; }

    [JsonPropertyName("splitBefore")]
    public string? SplitBefore { get; set; }

    [JsonPropertyName("slice")]
    public int? Slice { get; set; }
}
