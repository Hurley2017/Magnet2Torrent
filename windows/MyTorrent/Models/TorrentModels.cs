using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MyTorrent.Models;

public sealed class ProviderInfo
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string BaseUrl { get; init; } = string.Empty;
}

public sealed class ProviderStat
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = "empty"; // ok | empty | error | timeout
    public int Count { get; init; }
    public long DurationMs { get; init; }
    public string? Error { get; init; }

    public string BadgeText => Status switch
    {
        "ok" => "UP",
        "empty" => "0",
        _ => "DOWN"
    };

    public string DetailText => Status switch
    {
        "ok" => $"{Count} hits · {DurationMs}ms",
        "empty" => $"0 hits · {DurationMs}ms",
        "timeout" => "Timed out",
        _ => string.IsNullOrWhiteSpace(Error) ? "Error" : Error!
    };
}

public enum TorrentSpeedTier
{
    Slow,
    Moderate,
    Fast
}

public sealed class TorrentResult
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string Size { get; init; } = "N/A";
    public long SizeBytes { get; init; }
    public int Seeds { get; init; }
    public int Peers { get; init; }
    public string Time { get; init; } = string.Empty;
    public string? Magnet { get; set; }
    public string? Desc { get; init; }
    public bool IsExactMatch { get; set; }
    public bool HasUnknownSeeds { get; init; }

    public int TrackerCount { get; set; }
    public TorrentSpeedTier SpeedTier { get; set; } = TorrentSpeedTier.Slow;
    public string SpeedBadgeText { get; set; } = "Speed: Slow";
    public string SpeedBadgeTooltip { get; set; } = "Estimated download speed based on seeders and trackers";
    public string SpeedBadgeBackground { get; set; } = "#2A0B0E";
    public string SpeedBadgeBorder { get; set; } = "#991B1B";
    public string SpeedBadgeForeground { get; set; } = "#FCA5A5";

    public string RankText { get; set; } = "01";
    public string MetaLine => string.IsNullOrWhiteSpace(Time)
        ? $"//  {Provider}"
        : $"//  {Provider}  ·  {Time}";
    public string SeedsText => HasUnknownSeeds && Seeds <= 0 ? "Seeds: N/A" : $"Seeds: {Seeds}";
    public string PeersText => HasUnknownSeeds && Peers <= 0 ? "Peers: N/A" : $"Peers: {Peers}";
}

public sealed class MediaMetadata
{
    public string Type { get; init; } = "movie"; // movie | series
    public string Name { get; init; } = string.Empty;
    public string? Poster { get; init; }
    public string? Rating { get; init; }
    public string? Year { get; init; }
    public string? Runtime { get; init; }
    public List<string> Genres { get; init; } = new();
    public List<string>? Director { get; init; }
    public List<string>? Cast { get; init; }
    public string? Description { get; init; }
    public string? Country { get; init; }
    public string? Awards { get; init; }
    public int? EpisodesCount { get; init; }
    public int? SeasonsCount { get; init; }
    public string? ImdbId { get; init; }

    public string DossierHeader => Type == "series" ? "SERIES DOSSIER" : "MOVIE DOSSIER";
    public string? RatingBadge => string.IsNullOrWhiteSpace(Rating) ? null : $"IMDb {Rating}/10";

    public string SummaryLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Year)) parts.Add(Year!);
            if (!string.IsNullOrWhiteSpace(Runtime)) parts.Add(Runtime!);
            if (SeasonsCount.HasValue) parts.Add($"{SeasonsCount.Value} Seasons");
            if (EpisodesCount.HasValue) parts.Add($"{EpisodesCount.Value} Eps");
            return string.Join(" · ", parts);
        }
    }

    public string CreditsLine
    {
        get
        {
            var parts = new List<string>();
            if (Director is { Count: > 0 }) parts.Add("Director: " + string.Join(", ", Director));
            if (Cast is { Count: > 0 }) parts.Add("Cast: " + string.Join(", ", Cast));
            return string.Join(" · ", parts);
        }
    }
}

public sealed class SearchResponse
{
    public string Query { get; init; } = string.Empty;
    public int TotalRawHits { get; init; }
    public List<TorrentResult> Results { get; init; } = new();
    public List<ProviderStat> ProviderStats { get; init; } = new();
    public MediaMetadata? Media { get; init; }
    public long DurationMs { get; init; }
}

public sealed class SearchNavigationHistory
{
    private readonly Stack<(string Query, SearchResponse? Data)> _stack = new();

    public int Count => _stack.Count;

    public void RecordNavigation(string nextQuery, SearchResponse? currentData)
    {
        var currentQuery = currentData?.Query ?? string.Empty;
        if (string.Equals(nextQuery.Trim(), currentQuery, StringComparison.OrdinalIgnoreCase))
            return;
        _stack.Push((currentQuery, currentData));
    }

    public (string Query, SearchResponse? Data) Pop() => _stack.Pop();

    public void Clear() => _stack.Clear();
}

public sealed class MediaFileOption
{
    public int FileIndex { get; init; }
    public string Name { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public long Length { get; init; }
    public string SizeFormatted { get; init; } = string.Empty;
    public bool IsVideo { get; init; }
    public string DisplayLine => $"{RelativePath}  ({SizeFormatted})";
}

public sealed class AppSettings
{
    public bool TermsAccepted { get; set; }
    public string DownloadDirectory { get; set; } = string.Empty;
}

public sealed class PersistedDownloadEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string MagnetUri { get; set; } = string.Empty;
    public string SaveDirectory { get; set; } = string.Empty;
    public bool Paused { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class DownloadItemViewModel : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _stateText = "Starting";
    private double _progressPct;
    private string _sizeText = "Fetching metadata…";
    private string _speedText = "↓ 0 B/s  ·  ↑ 0 B/s";
    private string _peersText = "Peers: 0";
    private bool _isPaused;
    private bool _isComplete;
    private bool _canPlay;

    public required string Id { get; init; }
    public required string MagnetUri { get; init; }
    public required string SaveDirectory { get; set; }

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public string StateText
    {
        get => _stateText;
        set { if (_stateText != value) { _stateText = value; OnPropertyChanged(); OnPropertyChanged(nameof(TogglePauseText)); } }
    }

    public double ProgressPct
    {
        get => _progressPct;
        set { if (Math.Abs(_progressPct - value) > 0.01) { _progressPct = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProgressLabel)); } }
    }

    public string ProgressLabel => $"{ProgressPct:0.0}%";

    public string SizeText
    {
        get => _sizeText;
        set { if (_sizeText != value) { _sizeText = value; OnPropertyChanged(); } }
    }

    public string SpeedText
    {
        get => _speedText;
        set { if (_speedText != value) { _speedText = value; OnPropertyChanged(); } }
    }

    public string PeersText
    {
        get => _peersText;
        set { if (_peersText != value) { _peersText = value; OnPropertyChanged(); } }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set { if (_isPaused != value) { _isPaused = value; OnPropertyChanged(); OnPropertyChanged(nameof(TogglePauseText)); } }
    }

    public bool IsComplete
    {
        get => _isComplete;
        set { if (_isComplete != value) { _isComplete = value; OnPropertyChanged(); } }
    }

    public bool CanPlay
    {
        get => _canPlay;
        set { if (_canPlay != value) { _canPlay = value; OnPropertyChanged(); } }
    }

    public string TogglePauseText => IsPaused ? "Resume" : "Pause";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
