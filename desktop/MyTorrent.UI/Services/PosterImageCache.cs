using System.Collections.Concurrent;
using System.Net.Http;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace MyTorrent.UI.Services;

/// <summary>
/// Deterministic procedurally generated cover artwork + availability description shown
/// whenever a title has no poster URL or its remote cover image cannot be fetched.
/// </summary>
public sealed class ProceduralCoverSpec
{
    public required IBrush BackgroundBrush { get; init; }
    public required IBrush AccentBrush { get; init; }
    public required IBrush PrimaryOrbBrush { get; init; }
    public required IBrush SecondaryOrbBrush { get; init; }
    public required Thickness PrimaryOrbMargin { get; init; }
    public required Thickness SecondaryOrbMargin { get; init; }
    public required double GeometricRotationDeg { get; init; }
    public required double GeometricCornerRadius { get; init; }
    public required string Monogram { get; init; }
    public required string DisplayTitle { get; init; }
    public required string NoticeText { get; init; }
    public required string SeedKey { get; init; }
}

public static class ProceduralCoverGenerator
{
    private static readonly (string BgTop, string BgBottom, string Accent)[] CuratedPalettes =
    [
        ("#1E1B4B", "#090910", "#818CF8"), // Indigo midnight
        ("#4C0519", "#0B090C", "#FB7185"), // Cinema crimson
        ("#064E3B", "#070B0A", "#34D399"), // Emerald noir
        ("#172554", "#070A12", "#60A5FA"), // Sapphire slate
        ("#581C87", "#0A0712", "#C084FC"), // Velvet plum
        ("#7C2D12", "#0D0807", "#FB923C"), // Burnt amber
        ("#134E4A", "#070C0C", "#2DD4BF"), // Deep teal
        ("#701A75", "#0C070E", "#E879F9"), // Neon magenta
        ("#1E293B", "#080B10", "#38BDF8"), // Steel cyan
        ("#713F12", "#0C0A07", "#FACC15")  // Warm gold noir
    ];

    public static ProceduralCoverSpec Create(string? title, string? imdbId = null, string? type = null)
    {
        var safeTitle = string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim();
        var seedKey = !string.IsNullOrWhiteSpace(imdbId) ? $"{imdbId.Trim()}|{safeTitle}" : safeTitle;
        var hash = ComputeFnv1aHash(seedKey);

        var palette = CuratedPalettes[(int)(hash % (uint)CuratedPalettes.Length)];
        var bgTop = Color.Parse(palette.BgTop);
        var bgBottom = Color.Parse(palette.BgBottom);
        var accent = Color.Parse(palette.Accent);

        var flipDirection = (hash & 1) == 1;
        var backgroundBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(flipDirection ? 1 : 0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(flipDirection ? 0 : 1, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(bgTop, 0.0),
                new GradientStop(bgBottom, 1.0)
            }
        };

        var primaryOrbColor = Color.FromArgb(120, accent.R, accent.G, accent.B);
        var secondaryOrbColor = Color.FromArgb(85, bgTop.R, bgTop.G, bgTop.B);
        var orb1Brush = new RadialGradientBrush
        {
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(primaryOrbColor, 0.0),
                new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0)
            }
        };
        var orb2Brush = new RadialGradientBrush
        {
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(secondaryOrbColor, 0.0),
                new GradientStop(Color.FromArgb(0, bgTop.R, bgTop.G, bgTop.B), 1.0)
            }
        };

        var x1 = -40 + (int)((hash >> 6) % 70);
        var y1 = -25 + (int)((hash >> 12) % 60);
        var x2 = -30 + (int)((hash >> 18) % 65);
        var y2 = -30 + (int)((hash >> 24) % 55);

        var rotation = 14 + (hash >> 10) % 55;
        var radius = 12 + (hash >> 15) % 44;

        return new ProceduralCoverSpec
        {
            BackgroundBrush = backgroundBrush,
            AccentBrush = new SolidColorBrush(accent),
            PrimaryOrbBrush = orb1Brush,
            SecondaryOrbBrush = orb2Brush,
            PrimaryOrbMargin = new Thickness(0, y1, x1, 0),
            SecondaryOrbMargin = new Thickness(x2, 0, 0, y2),
            GeometricRotationDeg = flipDirection ? rotation : -rotation,
            GeometricCornerRadius = radius,
            Monogram = ExtractMonogram(safeTitle),
            DisplayTitle = safeTitle,
            NoticeText = "Cover is not available",
            SeedKey = seedKey
        };
    }

    private static string ExtractMonogram(string title)
    {
        var words = title.Split([' ', ':', '-', '_', '.', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";

        var meaningful = words
            .Where(w => !string.Equals(w, "the", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(w, "of", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(w, "a", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(w, "an", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (meaningful.Length == 0)
            meaningful = words;

        if (meaningful.Length == 1)
        {
            var chars = meaningful[0].Where(char.IsLetterOrDigit).Take(2).ToArray();
            return chars.Length > 0 ? new string(chars).ToUpperInvariant() : "?";
        }

        var first = meaningful[0].FirstOrDefault(char.IsLetterOrDigit);
        var second = meaningful[1].FirstOrDefault(char.IsLetterOrDigit);
        var mono = $"{first}{second}".Replace("\0", string.Empty).ToUpperInvariant();
        return string.IsNullOrWhiteSpace(mono) ? "?" : mono;
    }

    private static uint ComputeFnv1aHash(string input)
    {
        unchecked
        {
            const uint fnvOffsetBasis = 2166136261u;
            const uint fnvPrime = 16777619u;
            var hash = fnvOffsetBasis;
            foreach (var ch in input.ToLowerInvariant())
            {
                hash ^= ch;
                hash *= fnvPrime;
            }
            return hash;
        }
    }
}

/// <summary>
/// Thread-safe bounded byte cache for IMDb / Metahub poster &amp; backdrop images,
/// shared cleanly between Search and Library cards without storing UI bitmaps in Core models.
/// </summary>
public static class PosterImageCache
{
    private const int MaxEntries = 240;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly SemaphoreSlim ConcurrencyGate = new(6, 6);
    private static readonly ConcurrentDictionary<string, byte[]> ByteCache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<Bitmap?> LoadBitmapAsync(string? url, CancellationToken ct = default, int maxDecodeWidth = 320)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        try
        {
            if (!ByteCache.TryGetValue(url, out var bytes))
            {
                await ConcurrencyGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (!ByteCache.TryGetValue(url, out bytes))
                    {
                        bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
                        if (bytes.Length == 0) return null;
                        if (ByteCache.Count >= MaxEntries)
                        {
                            // Evict roughly half to avoid clearing everything at once
                            var toDrop = ByteCache.Keys.Take(MaxEntries / 2).ToList();
                            foreach (var k in toDrop)
                                ByteCache.TryRemove(k, out _);
                        }
                        ByteCache[url] = bytes;
                    }
                }
                finally
                {
                    ConcurrencyGate.Release();
                }
            }

            if (ct.IsCancellationRequested || bytes.Length == 0)
                return null;

            using var ms = new MemoryStream(bytes);
            return maxDecodeWidth > 0 ? Bitmap.DecodeToWidth(ms, maxDecodeWidth) : new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }
}
