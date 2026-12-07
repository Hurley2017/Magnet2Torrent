using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MyTorrent.Models;

public sealed class ProviderInfo
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string BaseUrl { get; init; } = string.Empty;
    public bool SupportsDirectMagnet { get; init; } = true;
}

public sealed class ProviderStat
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = "empty"; // ok | empty | error | timeout | loading
    public int Count { get; init; }
    public long DurationMs { get; init; }
    public string? Error { get; init; }

    public string BadgeText => Status switch
    {
        "ok" => "UP",
        "empty" => "0",
        "loading" => "...",
        _ => "DOWN"
    };

    public string DetailText => Status switch
    {
        "ok" => $"{Count} hits · {DurationMs}ms",
        "empty" => $"0 hits · {DurationMs}ms",
        "loading" => "Searching…",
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

public sealed class TorrentResult : INotifyPropertyChanged
{
    private bool _isExactMatch;
    private bool _isLikelyStreamable = true;
    private string _rankText = "01";
    private bool _isCopied;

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
    public string? Link { get; init; }

    public bool IsExactMatch
    {
        get => _isExactMatch;
        set { if (_isExactMatch != value) { _isExactMatch = value; OnPropertyChanged(); } }
    }

    public bool IsLikelyStreamable
    {
        get => _isLikelyStreamable;
        set
        {
            if (_isLikelyStreamable != value)
            {
                _isLikelyStreamable = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsNotLikelyStreamable));
            }
        }
    }

    public bool IsNotLikelyStreamable => !IsLikelyStreamable;

    public bool HasUnknownSeeds { get; init; }

    public int TrackerCount { get; set; }
    public TorrentSpeedTier SpeedTier { get; set; } = TorrentSpeedTier.Slow;
    public string SpeedBadgeText { get; set; } = "Speed: Slow";
    public string SpeedBadgeTooltip { get; set; } = "Estimated download speed based on seeders and trackers";
    public string SpeedBadgeBackground { get; set; } = "#2A0B0E";
    public string SpeedBadgeBorder { get; set; } = "#991B1B";
    public string SpeedBadgeForeground { get; set; } = "#FCA5A5";

    public string RankText
    {
        get => _rankText;
        set { if (_rankText != value) { _rankText = value; OnPropertyChanged(); } }
    }

    public bool IsCopied
    {
        get => _isCopied;
        set
        {
            if (_isCopied != value)
            {
                _isCopied = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CopyIconKind));
                OnPropertyChanged(nameof(CopyTooltip));
            }
        }
    }

    public string CopyIconKind => IsCopied ? "check" : "copy";
    public string CopyTooltip => IsCopied ? "Copied magnet URI!" : "Copy magnet:? URI";

    public string MetaLine => string.IsNullOrWhiteSpace(Time)
        ? $"{Provider}"
        : $"{Provider} · {Time}";
    public string SeedsText => HasUnknownSeeds && Seeds <= 0 ? "Seeds: N/A" : $"Seeds: {Seeds}";
    public string PeersText => HasUnknownSeeds && Peers <= 0 ? "Peers: N/A" : $"Peers: {Peers}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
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

    public string ExtensionBadge
    {
        get
        {
            var ext = Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
            return string.IsNullOrWhiteSpace(ext) ? (IsVideo ? "VIDEO" : "AUDIO") : ext;
        }
    }

    public string FolderPath
    {
        get
        {
            var normalized = RelativePath.Replace('\\', '/');
            var lastSlash = normalized.LastIndexOf('/');
            return lastSlash > 0 ? normalized[..lastSlash] : string.Empty;
        }
    }

    public bool HasFolderPath => !string.IsNullOrWhiteSpace(FolderPath);
    public string KindIcon => IsVideo ? "film" : "audio-lines";
    public string MediaTypeLabel => IsVideo ? "Video" : "Audio";
}

public sealed class AppSettings
{
    public bool TermsAccepted { get; set; }
    public string DownloadDirectory { get; set; } = string.Empty;
    public string ThemeMode { get; set; } = "Dark"; // System | Dark | Light
    public int MaxDownloadRateKBps { get; set; } = 0; // 0 = unlimited
    public int MaxUploadRateKBps { get; set; } = 0; // 0 = unlimited
    public int MaxConnections { get; set; } = 800;
    public bool HardwareDecoding { get; set; } = true;
    public string PreferredAudioLang { get; set; } = "eng";
    public string PreferredSubtitleLang { get; set; } = "eng";
    public string CloseToTrayBehavior { get; set; } = "WhenActive"; // WhenActive | Always | Never
    public string ProviderConfigUrl { get; set; } = "https://magnet2torrent-iota.vercel.app/providers.json";
    public List<string> RecentSearches { get; set; } = new();
}

public sealed class PersistedDownloadEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string MagnetUri { get; set; } = string.Empty;
    public string? TorrentFilePath { get; set; }
    public string SaveDirectory { get; set; } = string.Empty;
    public bool Paused { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record AggregateDownloadStats(
    int ActiveCount,
    int TotalCount,
    int PausedCount,
    int ErrorCount,
    long TotalDownloadRateBytes,
    long TotalUploadRateBytes,
    double WeightedProgressPct,
    bool HasError,
    bool AllPaused);

public sealed class DownloadItemViewModel : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _stateText = "Starting";
    private double _progressPct;
    private string _sizeText = "Fetching metadata…";
    private string _speedText = "↓ 0 B/s  ·  ↑ 0 B/s";
    private string _etaText = "—";
    private string _peersText = "Peers: 0";
    private bool _isPaused;
    private bool _isComplete;
    private bool _canPlay;
    private bool _isError;
    private bool _isFilesExpanded;
    private bool _isCopied;
    private string _activeDetailTab = "Files";
    private string _peerMapSummary = "Connecting to swarm…";
    private double _seederRatioPct;
    private int _connectedPeerCount;
    private int _trackerCount;
    private long _downloadRateBytes;
    private long _uploadRateBytes;
    private long _totalBytes;
    private long _downloadedBytes;

    public required string Id { get; init; }
    public required string MagnetUri { get; init; }
    public string? TorrentFilePath { get; set; }
    public required string SaveDirectory { get; set; }
    public System.Collections.ObjectModel.ObservableCollection<DownloadFileItem> Files { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<DownloadPeerItem> Peers { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<DownloadTrackerItem> Trackers { get; } = new();

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public string StateText
    {
        get => _stateText;
        set
        {
            if (_stateText != value)
            {
                _stateText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TogglePauseText));
                NotifyStateToneChanged();
            }
        }
    }

    public bool IsError
    {
        get => _isError;
        set
        {
            if (_isError != value)
            {
                _isError = value;
                OnPropertyChanged();
                NotifyStateToneChanged();
            }
        }
    }

    public bool IsFilesExpanded
    {
        get => _isFilesExpanded;
        set { if (_isFilesExpanded != value) { _isFilesExpanded = value; OnPropertyChanged(); } }
    }

    public bool IsCopied
    {
        get => _isCopied;
        set
        {
            if (_isCopied != value)
            {
                _isCopied = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CopyIconKind));
                OnPropertyChanged(nameof(CopyTooltip));
            }
        }
    }

    public string CopyIconKind => IsCopied ? "check" : "copy";
    public string CopyTooltip => IsCopied ? "Copied magnet URI!" : "Copy magnet:? URI";

    public string ActiveDetailTab
    {
        get => _activeDetailTab;
        set
        {
            if (_activeDetailTab != value)
            {
                _activeDetailTab = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFilesTabActive));
                OnPropertyChanged(nameof(IsPeersTabActive));
                OnPropertyChanged(nameof(IsTrackersTabActive));
            }
        }
    }

    public bool IsFilesTabActive => ActiveDetailTab == "Files";
    public bool IsPeersTabActive => ActiveDetailTab == "Peers";
    public bool IsTrackersTabActive => ActiveDetailTab == "Trackers";

    public string PeerMapSummary
    {
        get => _peerMapSummary;
        set { if (_peerMapSummary != value) { _peerMapSummary = value; OnPropertyChanged(); } }
    }

    public double SeederRatioPct
    {
        get => _seederRatioPct;
        set { if (Math.Abs(_seederRatioPct - value) > 0.1) { _seederRatioPct = value; OnPropertyChanged(); } }
    }

    public int ConnectedPeerCount
    {
        get => _connectedPeerCount;
        set { if (_connectedPeerCount != value) { _connectedPeerCount = value; OnPropertyChanged(); OnPropertyChanged(nameof(PeersTabLabel)); } }
    }

    public int TrackerCount
    {
        get => _trackerCount;
        set { if (_trackerCount != value) { _trackerCount = value; OnPropertyChanged(); OnPropertyChanged(nameof(TrackersTabLabel)); } }
    }

    public string FilesTabLabel => Files.Count > 0 ? $"Files ({Files.Count})" : "Files";
    public string PeersTabLabel => ConnectedPeerCount > 0 ? $"Peer Map ({ConnectedPeerCount})" : "Peer Map";
    public string TrackersTabLabel => TrackerCount > 0 ? $"Trackers ({TrackerCount})" : "Trackers";

    public void NotifyFilesCountChanged() => OnPropertyChanged(nameof(FilesTabLabel));

    public bool IsErrorState => IsError;
    public bool IsCompletedState => !IsError && IsComplete;
    public bool IsPausedState => !IsError && !IsComplete && IsPaused;
    public bool IsDownloadingState => !IsError && !IsComplete && !IsPaused;

    private void NotifyStateToneChanged()
    {
        OnPropertyChanged(nameof(IsErrorState));
        OnPropertyChanged(nameof(IsCompletedState));
        OnPropertyChanged(nameof(IsPausedState));
        OnPropertyChanged(nameof(IsDownloadingState));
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

    public string EtaText
    {
        get => _etaText;
        set { if (_etaText != value) { _etaText = value; OnPropertyChanged(); } }
    }

    public string PeersText
    {
        get => _peersText;
        set { if (_peersText != value) { _peersText = value; OnPropertyChanged(); } }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused != value)
            {
                _isPaused = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TogglePauseText));
                OnPropertyChanged(nameof(TogglePauseIconKind));
                NotifyStateToneChanged();
            }
        }
    }

    public bool IsComplete
    {
        get => _isComplete;
        set
        {
            if (_isComplete != value)
            {
                _isComplete = value;
                OnPropertyChanged();
                NotifyStateToneChanged();
            }
        }
    }

    public bool CanPlay
    {
        get => _canPlay;
        set { if (_canPlay != value) { _canPlay = value; OnPropertyChanged(); } }
    }

    public long DownloadRateBytes
    {
        get => _downloadRateBytes;
        set { if (_downloadRateBytes != value) { _downloadRateBytes = value; OnPropertyChanged(); } }
    }

    public long UploadRateBytes
    {
        get => _uploadRateBytes;
        set { if (_uploadRateBytes != value) { _uploadRateBytes = value; OnPropertyChanged(); } }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set { if (_totalBytes != value) { _totalBytes = value; OnPropertyChanged(); } }
    }

    public long DownloadedBytes
    {
        get => _downloadedBytes;
        set { if (_downloadedBytes != value) { _downloadedBytes = value; OnPropertyChanged(); } }
    }

    public string TogglePauseText => IsPaused ? "Resume" : "Pause";
    public string TogglePauseIconKind => IsPaused ? "play" : "pause";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public sealed class DownloadFileItem : INotifyPropertyChanged
{
    private bool _isIncluded = true;
    private double _progressPct;

    public required string DownloadId { get; init; }
    public int FileIndex { get; init; }
    public string RelativePath { get; init; } = string.Empty;
    public string SizeFormatted { get; init; } = string.Empty;

    public double ProgressPct
    {
        get => _progressPct;
        set
        {
            if (Math.Abs(_progressPct - value) > 0.1)
            {
                _progressPct = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressLabel));
            }
        }
    }

    public string ProgressLabel => $"{ProgressPct:0.0}%";

    public bool IsIncluded
    {
        get => _isIncluded;
        set { if (_isIncluded != value) { _isIncluded = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public sealed record DownloadPeerItem(
    string Endpoint,
    string Client,
    string Role,
    bool IsSeeder,
    string ProgressLabel,
    string DownloadRateText,
    string UploadRateText,
    string Direction);

public sealed record DownloadTrackerItem(
    string Url,
    string Status,
    bool IsWorking,
    bool IsError,
    string LastAnnounceText,
    string Message);
