using System.Collections.ObjectModel;
using System.Text.Json;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Connections;
using MonoTorrent.PieceWriter;
using MyTorrent.Models;

namespace MyTorrent.Services;

public sealed record ActiveStreamHandle(
    string Title,
    string StreamUri,
    MediaFileOption CurrentFile,
    IReadOnlyList<MediaFileOption> Playlist,
    IReadOnlyList<string> SubtitleUris,
    TorrentManager Manager,
    bool IsTemporaryStream,
    string MagnetUri = "");

/// <summary>
/// Two-stage stream buffer, both as fractions [0..1] of the streamed file:
/// <paramref name="VerifiedEnd"/> = fully downloaded &amp; verified (consumable) data ahead of the playhead,
/// <paramref name="InProgressEnd"/> = <paramref name="VerifiedEnd"/> plus bytes received for the piece still downloading.
/// </summary>
public readonly record struct StreamBufferRanges(double VerifiedEnd, double InProgressEnd);

public sealed record StreamStatsSnapshot(
    string StateLabel,
    string SpeedText,
    int Peers,
    double BufferedPct,
    long DownloadRateBytesPerSec = 0,
    long FileLengthBytes = 0,
    long InitialPieceDownloadedBytes = 0,
    long InitialPieceLengthBytes = 0,
    bool IsWaitingForInitialPiece = false,
    bool IsWaitingForMetadata = false);

public sealed class TorrentEngineService : IAsyncDisposable
{
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".ts", ".wmv", ".mpg", ".mpeg", ".flv", ".3gp", ".ogv",
        ".mp3", ".flac", ".aac", ".m4a", ".opus", ".wav"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".m4v", ".ts", ".wmv", ".mpg", ".mpeg", ".flv", ".3gp", ".ogv"
    };

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _appDataDir;
    private readonly string _downloadsManifestPath;
    private readonly string _streamTempRoot;
    private readonly Action<Action>? _uiDispatcher;
    private readonly Func<bool>? _isOnUiThread;
    private readonly Func<IReadOnlyList<string>> _trackersProvider;
    private readonly ClientEngine _engine;
    private readonly TorrentMediaHttpServer _mediaHttpServer = new();
    private readonly Dictionary<string, TorrentManager> _downloadManagers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FastStreamingPieceRequester> _streamRequesters = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pausedDownloadIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _streamLock = new(1, 1);
    private long _streamGeneration;

    private TorrentManager? _tempStreamManager;
    private TorrentManager? _activeStreamManager;
    private ITorrentManagerFile? _activeStreamFile;
    private CancellationTokenSource? _activeMediaSessionCts;
    private string? _tempStreamDir;
    private Timer? _pollTimer;
    private int _pollTickCount;
    private volatile bool _isDisposing;

    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = new();
    public string ActiveStreamTitle { get; private set; } = string.Empty;
    public bool IsActiveStreamTemporary => _tempStreamManager != null && ReferenceEquals(_activeStreamManager, _tempStreamManager);
    public EngineSettings EngineSettings => _engine.Settings;
    public TimeSpan StreamMetadataTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan StreamInitialPieceTimeout { get; set; } = TimeSpan.FromSeconds(35);

    public int ActiveDownloadCount => _downloadManagers.Count(kvp =>
        !_pausedDownloadIds.Contains(kvp.Key) &&
        !kvp.Value.Complete &&
        kvp.Value.State is TorrentState.Starting or TorrentState.Metadata or TorrentState.FetchingHashes or TorrentState.Hashing or TorrentState.Downloading);

    public bool HasActiveDownloads => ActiveDownloadCount > 0;

    public event Action<StreamStatsSnapshot>? ActiveStreamStatsUpdated;
    public event Action<AggregateDownloadStats>? AggregateStatsUpdated;
    public event Action<string>? EngineError;

    public TorrentEngineService(
        SettingsService settingsService,
        Action<Action>? uiDispatcher = null,
        Func<IReadOnlyList<string>>? trackersProvider = null,
        Func<bool>? isOnUiThread = null)
    {
        _appDataDir = settingsService.AppDataDirectory;
        _uiDispatcher = uiDispatcher;
        _isOnUiThread = isOnUiThread;
        _trackersProvider = trackersProvider ?? (() => SearchService.AllPublicTrackers);
        _downloadsManifestPath = Path.Combine(_appDataDir, "downloads.json");
        _streamTempRoot = Path.Combine(Path.GetTempPath(), "MyTorrent-Streams");
        Directory.CreateDirectory(_streamTempRoot);

        var cacheDir = Path.Combine(_appDataDir, "cache");
        Directory.CreateDirectory(cacheDir);

        var settings = new EngineSettingsBuilder
        {
            CacheDirectory = cacheDir,
            AllowedEncryption = [EncryptionType.PlainText, EncryptionType.RC4Header, EncryptionType.RC4Full],
            AllowHaveSuppression = false,
            AllowLocalPeerDiscovery = true,
            AllowPortForwarding = true,
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            ConnectionTimeout = TimeSpan.FromSeconds(7),
            StaleRequestTimeout = TimeSpan.FromSeconds(15),
            DiskCacheBytes = 256 * 1024 * 1024,
            DiskCachePolicy = CachePolicy.ReadsAndWrites,
            MaximumOpenFiles = 512,
            MaximumConnections = 800,
            MaximumHalfOpenConnections = 56,
            MaximumDownloadRate = 0,
            MaximumUploadRate = 0,
            MaximumDiskReadRate = 0,
            MaximumDiskWriteRate = 0,
            WebSeedConnectionTimeout = TimeSpan.FromSeconds(10),
            WebSeedDelay = TimeSpan.FromSeconds(3)
        }.ToSettings();

        var factories = Factories.Default
            .WithStreamingPieceRequesterCreator(() => new FastStreamingPieceRequester());

        _engine = new ClientEngine(settings, factories);
    }

    private static TorrentSettings CreateHighSpeedTorrentSettings() => new TorrentSettingsBuilder
    {
        AllowDht = true,
        AllowPeerExchange = true,
        MaximumConnections = 350,
        MaximumDownloadRate = 0,
        MaximumUploadRate = 0,
        UploadSlots = 24
    }.ToSettings();

    public async Task ApplyRuntimeSettingsAsync(AppSettings appSettings)
    {
        var maxDownBytes = Math.Max(0, appSettings.MaxDownloadRateKBps) * 1024;
        var maxUpBytes = Math.Max(0, appSettings.MaxUploadRateKBps) * 1024;
        var maxConn = Math.Clamp(appSettings.MaxConnections <= 0 ? 800 : appSettings.MaxConnections, 50, 2000);

        var updated = new EngineSettingsBuilder(_engine.Settings)
        {
            MaximumDownloadRate = maxDownBytes,
            MaximumUploadRate = maxUpBytes,
            MaximumConnections = maxConn
        }.ToSettings();

        await _engine.UpdateSettingsAsync(updated).ConfigureAwait(false);
    }

    private List<string> CollectAllTrackerUrls(MagnetLink magnet)
    {
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (magnet.AnnounceUrls != null)
        {
            foreach (var tr in magnet.AnnounceUrls)
            {
                if (!string.IsNullOrWhiteSpace(tr) && seen.Add(tr.Trim()))
                    merged.Add(tr.Trim());
            }
        }
        foreach (var tr in _trackersProvider())
        {
            if (!string.IsNullOrWhiteSpace(tr) && seen.Add(tr.Trim()))
                merged.Add(tr.Trim());
        }
        return merged;
    }

    private List<string> CollectAllTrackerUrls(Torrent torrent)
    {
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tier in torrent.AnnounceUrls)
        {
            foreach (var tr in tier)
            {
                if (!string.IsNullOrWhiteSpace(tr) && seen.Add(tr.Trim()))
                    merged.Add(tr.Trim());
            }
        }
        foreach (var tr in _trackersProvider())
        {
            if (!string.IsNullOrWhiteSpace(tr) && seen.Add(tr.Trim()))
                merged.Add(tr.Trim());
        }
        return merged;
    }

    private static MagnetLink CreateSeedMagnet(MagnetLink magnet, List<string> allTrackers)
    {
        var initialTier = allTrackers.Count > 0 ? new[] { allTrackers[0] } : Array.Empty<string>();
        return new MagnetLink(magnet.InfoHashes, magnet.Name, initialTier, magnet.Webseeds, magnet.Size);
    }

    public static string BuildEnrichedMagnetUri(TorrentManager manager)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trackers = new List<string>();

        void AddTracker(string? url)
        {
            if (!string.IsNullOrWhiteSpace(url) && seen.Add(url.Trim()))
                trackers.Add(url.Trim());
        }

        if (manager.MagnetLink?.AnnounceUrls != null)
        {
            foreach (var tr in manager.MagnetLink.AnnounceUrls)
                AddTracker(tr);
        }

        foreach (var tier in manager.TrackerManager.Tiers)
        {
            foreach (var tr in tier.Trackers)
                AddTracker(tr.Uri.AbsoluteUri);
        }

        foreach (var tr in SearchService.AllPublicTrackers)
            AddTracker(tr);

        var name = manager.Torrent?.Name ?? manager.Name ?? manager.MagnetLink?.Name;
        var size = manager.Torrent?.Size ?? manager.MagnetLink?.Size;
        var full = new MagnetLink(manager.InfoHashes, name, trackers, manager.MagnetLink?.Webseeds, size);
        return full.ToV1String();
    }

    private static async Task AttachAllTrackerTiersAsync(TorrentManager manager, List<string> trackers)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tier in manager.TrackerManager.Tiers)
        {
            foreach (var t in tier.Trackers)
                existing.Add(t.Uri.AbsoluteUri);
        }

        foreach (var raw in trackers)
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) continue;
            if (!existing.Add(uri.AbsoluteUri)) continue;
            try
            {
                await manager.TrackerManager.AddTrackerAsync(uri).ConfigureAwait(false);
            }
            catch
            {
                // Ignore unsupported tracker URI schemes
            }
        }
    }

    public int GetTrackerTierCount(string id) =>
        _downloadManagers.TryGetValue(id, out var mgr) ? mgr.TrackerManager.Tiers.Count : 0;

    public double GetBufferedEndFraction(string? streamUri, double playbackFraction) =>
        _mediaHttpServer.GetBufferedEndFraction(streamUri, playbackFraction);

    public StreamBufferRanges GetStreamBufferRanges(string? streamUri, double playbackFraction) =>
        _mediaHttpServer.GetBufferRanges(streamUri, playbackFraction);

    public static string FormatEta(long remainingBytes, long downloadRateBytesPerSec, bool isComplete, bool isPaused)
    {
        if (isComplete) return "Done";
        if (isPaused) return "Paused";
        if (remainingBytes <= 0 || downloadRateBytesPerSec <= 0) return "∞";

        var seconds = (long)Math.Ceiling((double)remainingBytes / downloadRateBytesPerSec);
        if (seconds < 60) return $"{seconds}s";
        if (seconds < 3600) return $"{seconds / 60}m {seconds % 60}s";
        var hours = seconds / 3600;
        var mins = (seconds % 3600) / 60;
        if (hours < 24) return $"{hours}h {mins}m";
        var days = hours / 24;
        return $"{days}d {hours % 24}h";
    }

    private static (long TotalBytes, long DownloadedBytes, double ProgressPct, bool IsComplete, bool HasSelectedFiles) ComputeSelectedTransferStats(TorrentManager mgr)
    {
        if (mgr.HasMetadata && mgr.Files.Count > 0)
        {
            var selected = mgr.Files.Where(f => f.Priority != Priority.DoNotDownload).ToList();
            if (selected.Count == 0)
                return (0, 0, 0, false, false);

            var total = selected.Sum(f => f.Length);
            var allDone = mgr.Complete || selected.All(f => f.BitField.AllTrue);
            var got = allDone
                ? total
                : Math.Clamp(
                    selected.Sum(f => f.BitField.AllTrue
                        ? f.Length
                        : (long)Math.Round(f.Length * Math.Clamp(f.BitField.PercentComplete / 100.0, 0.0, 1.0))),
                    0,
                    total);
            var pct = total > 0 ? Math.Round((double)got / total * 100.0, 1) : 100.0;
            return (total, got, pct, allDone, true);
        }

        var fallbackTotal = mgr.Torrent?.Size ?? 0;
        var fallbackGot = fallbackTotal > 0
            ? ComputeDownloadedBytes(fallbackTotal, mgr.Progress, mgr.Complete)
            : mgr.Monitor.DataBytesReceived;
        var fallbackComplete = mgr.Complete || mgr.Progress >= 100.0;
        return (fallbackTotal, fallbackGot, Math.Round(mgr.Progress, 1), fallbackComplete, true);
    }

    public AggregateDownloadStats GetAggregateStats()
    {
        var totalCount = Downloads.Count;
        var activeCount = 0;
        var pausedCount = 0;
        var errorCount = 0;
        long totalDownRate = 0;
        long totalUpRate = 0;
        long weightedTotalBytes = 0;
        long weightedDoneBytes = 0;
        double fallbackPctSum = 0;
        int fallbackPctCount = 0;

        foreach (var vm in Downloads)
        {
            if (!_downloadManagers.TryGetValue(vm.Id, out var mgr)) continue;

            var isUserPaused = _pausedDownloadIds.Contains(vm.Id);
            if (mgr.State == TorrentState.Error)
                errorCount++;
            else if (isUserPaused || mgr.State is TorrentState.Paused or TorrentState.Stopped)
            {
                if (!mgr.Complete) pausedCount++;
            }
            else if (!mgr.Complete && mgr.State is TorrentState.Starting or TorrentState.Metadata or TorrentState.FetchingHashes or TorrentState.Hashing or TorrentState.Downloading)
            {
                activeCount++;
            }

            totalDownRate += mgr.Monitor.DownloadRate;
            totalUpRate += mgr.Monitor.UploadRate;

            if (!mgr.Complete)
            {
                var stats = ComputeSelectedTransferStats(mgr);
                if (stats.HasSelectedFiles && !stats.IsComplete)
                {
                    if (stats.TotalBytes > 0)
                    {
                        weightedTotalBytes += stats.TotalBytes;
                        weightedDoneBytes += stats.DownloadedBytes;
                    }
                    else
                    {
                        fallbackPctSum += Math.Clamp(stats.ProgressPct, 0, 100);
                        fallbackPctCount++;
                    }
                }
            }
        }

        double weightedPct = 0;
        if (weightedTotalBytes > 0)
            weightedPct = Math.Round((double)weightedDoneBytes / weightedTotalBytes * 100.0, 1);
        else if (fallbackPctCount > 0)
            weightedPct = Math.Round(fallbackPctSum / fallbackPctCount, 1);
        else if (totalCount > 0)
            weightedPct = 100.0;

        return new AggregateDownloadStats(
            ActiveCount: activeCount,
            TotalCount: totalCount,
            PausedCount: pausedCount,
            ErrorCount: errorCount,
            TotalDownloadRateBytes: totalDownRate,
            TotalUploadRateBytes: totalUpRate,
            WeightedProgressPct: weightedPct,
            HasError: errorCount > 0,
            AllPaused: totalCount > 0 && activeCount == 0 && pausedCount > 0);
    }

    private static async Task StartAndAnnounceAsync(TorrentManager manager)
    {
        await manager.StartAsync();
        TriggerPeerDiscovery(manager);
    }

    private static void TriggerPeerDiscovery(TorrentManager manager)
    {
        _ = manager.TrackerManager.AnnounceAsync(CancellationToken.None);
        _ = manager.DhtAnnounceAsync();
        _ = manager.LocalPeerAnnounceAsync();
    }

    private async Task<FastStreamingPieceRequester> EnsureStreamingPickerAsync(
        TorrentManager manager,
        string infoHex,
        CancellationToken ct)
    {
        if (_streamRequesters.TryGetValue(infoHex, out var existingRequester))
            return existingRequester;

        if (manager.State != TorrentState.Stopped)
            await manager.StopAsync(TimeSpan.FromSeconds(2));

        ct.ThrowIfCancellationRequested();
        var requester = new FastStreamingPieceRequester();
        await manager.ChangePickerAsync(requester);
        _streamRequesters[infoHex] = requester;
        return requester;
    }

    private static async Task ApplyStreamPrioritiesAsync(
        TorrentManager manager,
        IReadOnlyList<(ITorrentManagerFile File, int Index)> indexedFiles,
        int targetIndex,
        ITorrentManagerFile targetFile,
        bool isTemp)
    {
        if (isTemp)
        {
            foreach (var entry in indexedFiles)
            {
                if (entry.Index == targetIndex)
                    await manager.SetFilePriorityAsync(entry.File, Priority.Highest);
                else if (IsSubtitleFile(entry.File.Path) && entry.File.Length <= 2_000_000)
                    await manager.SetFilePriorityAsync(entry.File, Priority.High);
                else
                    await manager.SetFilePriorityAsync(entry.File, Priority.DoNotDownload);
            }
        }
        else
        {
            await manager.SetFilePriorityAsync(targetFile, Priority.Highest);
        }
    }

    public static long ComputeDownloadedBytes(long totalBytes, double progressPct, bool complete)
    {
        if (totalBytes <= 0) return 0;
        if (complete || progressPct >= 100.0) return totalBytes;
        return Math.Clamp((long)Math.Round(totalBytes * (Math.Clamp(progressPct, 0.0, 100.0) / 100.0)), 0, totalBytes);
    }

    public static string HumanizeBytesZeroSafe(long bytes)
        => bytes <= 0 ? "0 B" : SearchService.HumanizeSize(bytes);

    public static bool IsStreamableMediaFile(string fileName)
        => MediaExtensions.Contains(Path.GetExtension(fileName ?? string.Empty));

    public static bool IsVideoFile(string fileName)
        => VideoExtensions.Contains(Path.GetExtension(fileName ?? string.Empty));

    public static bool IsSubtitleFile(string fileName)
        => SubtitleExtensions.Contains(Path.GetExtension(fileName ?? string.Empty));

    public async Task InitializeAsync()
    {
        await RestoreDownloadsAsync();
        _pollTimer = new Timer(_ => PollStatsSafe(), null, TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(900));
    }

    private async Task RestoreDownloadsAsync()
    {
        if (!File.Exists(_downloadsManifestPath)) return;
        List<PersistedDownloadEntry>? entries = null;
        try
        {
            var json = await File.ReadAllTextAsync(_downloadsManifestPath);
            entries = JsonSerializer.Deserialize<List<PersistedDownloadEntry>>(json, JsonOptions);
        }
        catch
        {
            return;
        }

        if (entries == null || entries.Count == 0) return;

        foreach (var entry in entries)
        {
            try
            {
                Directory.CreateDirectory(entry.SaveDirectory);
                if (!string.IsNullOrWhiteSpace(entry.TorrentFilePath) && File.Exists(entry.TorrentFilePath))
                {
                    var torrent = await Torrent.LoadAsync(entry.TorrentFilePath);
                    await AddTorrentDownloadInternalAsync(torrent, entry.TorrentFilePath, entry.Id, entry.Name, entry.SaveDirectory, startImmediately: !entry.Paused);
                }
                else if (!string.IsNullOrWhiteSpace(entry.MagnetUri) && MagnetLink.TryParse(entry.MagnetUri, out var magnet))
                {
                    await AddDownloadInternalAsync(magnet, entry.Id, entry.Name, entry.SaveDirectory, startImmediately: !entry.Paused);
                }
                else
                {
                    continue;
                }

                if (entry.Paused)
                {
                    _pausedDownloadIds.Add(entry.Id);
                    var vm = Downloads.FirstOrDefault(d => d.Id == entry.Id);
                    if (vm != null)
                    {
                        vm.IsPaused = true;
                        vm.StateText = "Paused";
                        vm.EtaText = "Paused";
                    }
                }
            }
            catch
            {
                // Skip invalid restored entries without blocking startup
            }
        }
    }

    private void SaveDownloadsManifest()
    {
        try
        {
            var list = Downloads.Select(d => new PersistedDownloadEntry
            {
                Id = d.Id,
                Name = d.Name,
                MagnetUri = d.MagnetUri,
                TorrentFilePath = d.TorrentFilePath,
                SaveDirectory = d.SaveDirectory,
                Paused = d.IsPaused
            }).ToList();

            var json = JsonSerializer.Serialize(list, JsonOptions);
            File.WriteAllText(_downloadsManifestPath, json);
        }
        catch
        {
            // Non-fatal persistence warning
        }
    }

    private void RunOnUiThread(Action action)
    {
        if (_uiDispatcher == null || (_isOnUiThread?.Invoke() ?? false))
        {
            action();
            return;
        }

        var done = new ManualResetEventSlim(false);
        Exception? captured = null;
        _uiDispatcher(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
            finally { done.Set(); }
        });
        done.Wait();
        if (captured != null) throw captured;
    }

    private void PostOnUiThread(Action action)
    {
        if (_uiDispatcher == null || (_isOnUiThread?.Invoke() ?? false))
            action();
        else
            _uiDispatcher(action);
    }

    private TorrentManager? FindManagerByInfoHashes(InfoHashes hashes)
    {
        var hex = hashes.V1OrV2.ToHex();
        return _engine.Torrents.FirstOrDefault(t => string.Equals(t.InfoHashes.V1OrV2.ToHex(), hex, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<DownloadItemViewModel> StartDownloadAsync(string magnetUri, string? title, string saveDirectory)
    {
        if (!MagnetLink.TryParse(magnetUri, out var magnet))
            throw new ArgumentException("Invalid magnet:? URI.");

        var infoHex = magnet.InfoHashes.V1OrV2.ToHex();
        var existingVm = Downloads.FirstOrDefault(d => d.Id.Equals(infoHex, StringComparison.OrdinalIgnoreCase));
        if (existingVm != null)
        {
            if (existingVm.IsPaused)
                await ResumeDownloadAsync(existingVm.Id);
            return existingVm;
        }

        Directory.CreateDirectory(saveDirectory);
        var displayName = !string.IsNullOrWhiteSpace(title)
            ? title!
            : (!string.IsNullOrWhiteSpace(magnet.Name) ? magnet.Name : infoHex);

        if (_tempStreamManager != null &&
            string.Equals(_tempStreamManager.InfoHashes.V1OrV2.ToHex(), infoHex, StringComparison.OrdinalIgnoreCase))
        {
            return await PromoteTempStreamToDownloadAsync(magnet, infoHex, displayName, saveDirectory);
        }

        await AddDownloadInternalAsync(magnet, infoHex, displayName, saveDirectory, startImmediately: true);
        SaveDownloadsManifest();
        return Downloads.First(d => d.Id == infoHex);
    }

    public async Task<DownloadItemViewModel> StartDownloadFromTorrentFileAsync(
        string torrentFilePath,
        string? title,
        string saveDirectory)
    {
        if (string.IsNullOrWhiteSpace(torrentFilePath) || !File.Exists(torrentFilePath))
            throw new FileNotFoundException("Torrent file not found.", torrentFilePath);

        var torrent = await Torrent.LoadAsync(torrentFilePath);
        var infoHex = torrent.InfoHashes.V1OrV2.ToHex();
        var existingVm = Downloads.FirstOrDefault(d => d.Id.Equals(infoHex, StringComparison.OrdinalIgnoreCase));
        if (existingVm != null)
        {
            if (existingVm.IsPaused)
                await ResumeDownloadAsync(existingVm.Id);
            return existingVm;
        }

        Directory.CreateDirectory(saveDirectory);
        var displayName = !string.IsNullOrWhiteSpace(title)
            ? title!
            : (!string.IsNullOrWhiteSpace(torrent.Name) ? torrent.Name : Path.GetFileNameWithoutExtension(torrentFilePath));

        // Copy .torrent into cache so restore works even if original file is moved/deleted
        var torrentsCacheDir = Path.Combine(_appDataDir, "torrents");
        Directory.CreateDirectory(torrentsCacheDir);
        var cachedTorrentCopy = Path.Combine(torrentsCacheDir, $"{infoHex}.torrent");
        if (!string.Equals(Path.GetFullPath(torrentFilePath), Path.GetFullPath(cachedTorrentCopy), StringComparison.OrdinalIgnoreCase))
            File.Copy(torrentFilePath, cachedTorrentCopy, overwrite: true);

        await AddTorrentDownloadInternalAsync(torrent, cachedTorrentCopy, infoHex, displayName, saveDirectory, startImmediately: true);
        SaveDownloadsManifest();
        return Downloads.First(d => d.Id == infoHex);
    }

    public async Task<ActiveStreamHandle?> StartStreamFromTorrentFileAsync(
        string torrentFilePath,
        string? title,
        Func<IReadOnlyList<MediaFileOption>, Task<MediaFileOption?>> pickMediaFile,
        int? preferredFileIndex = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(torrentFilePath) || !File.Exists(torrentFilePath))
            throw new FileNotFoundException("Torrent file not found.", torrentFilePath);

        var torrent = await Torrent.LoadAsync(torrentFilePath);
        var infoHex = torrent.InfoHashes.V1OrV2.ToHex();

        // Pre-seed MonoTorrent metadata cache so StartStreamAsync has instant metadata without peer wait
        Directory.CreateDirectory(_engine.Settings.MetadataCacheDirectory);
        var cachedMetaPath = Path.Combine(_engine.Settings.MetadataCacheDirectory, $"{infoHex}.torrent");
        if (!File.Exists(cachedMetaPath))
            File.Copy(torrentFilePath, cachedMetaPath, overwrite: true);

        var allTrackers = CollectAllTrackerUrls(torrent);
        var magnet = new MagnetLink(torrent.InfoHashes, torrent.Name, allTrackers, null, torrent.Size);
        return await StartStreamAsync(
            magnet.ToV1String(),
            !string.IsNullOrWhiteSpace(title) ? title : torrent.Name,
            pickMediaFile,
            preferredFileIndex,
            ct);
    }

    /// <summary>
    /// Live stream-to-download migration: promotes the currently playing temporary stream
    /// into a permanent download in saveDirectory without interrupting video playback.
    /// </summary>
    public async Task<DownloadItemViewModel?> SaveActiveStreamToDownloadsAsync(string saveDirectory)
    {
        var tempMgr = _tempStreamManager;
        if (tempMgr == null)
            return null;

        var infoHex = tempMgr.InfoHashes.V1OrV2.ToHex();
        var enrichedMagnet = BuildEnrichedMagnetUri(tempMgr);
        if (!MagnetLink.TryParse(enrichedMagnet, out var magnet))
            return null;

        Directory.CreateDirectory(saveDirectory);
        var displayName = !string.IsNullOrWhiteSpace(ActiveStreamTitle)
            ? ActiveStreamTitle
            : (tempMgr.Torrent?.Name ?? infoHex);

        return await PromoteTempStreamToDownloadAsync(magnet, infoHex, displayName, saveDirectory);
    }

    private async Task<DownloadItemViewModel> PromoteTempStreamToDownloadAsync(
        MagnetLink magnet,
        string infoHex,
        string displayName,
        string saveDirectory)
    {
        if (!await _streamLock.WaitAsync(TimeSpan.FromSeconds(2)))
            throw new InvalidOperationException("Stream is still initializing — try clicking Download again in a moment.");

        TorrentManager? oldTempMgr = null;
        try
        {
            if (_tempStreamManager == null ||
                !string.Equals(_tempStreamManager.InfoHashes.V1OrV2.ToHex(), infoHex, StringComparison.OrdinalIgnoreCase))
            {
                await AddDownloadInternalAsync(magnet, infoHex, displayName, saveDirectory, startImmediately: true);
                SaveDownloadsManifest();
                return Downloads.First(d => d.Id == infoHex);
            }

            oldTempMgr = _tempStreamManager;
            var oldTempDir = _tempStreamDir;
            var wasActiveStream = ReferenceEquals(_activeStreamManager, oldTempMgr);
            var activeFilePath = _activeStreamFile?.Path;
            var oldCursor = _streamRequesters.TryGetValue(infoHex, out var prevReq) ? prevReq.CursorPiece : -1;

            _mediaHttpServer.BeginMigration(oldTempMgr);
            await StopManagerBoundedAsync(oldTempMgr);
            await Task.Delay(50);

            _tempStreamManager = null;
            _tempStreamDir = null;
            _streamRequesters.Remove(infoHex);

            var removeTask = _engine.RemoveAsync(oldTempMgr, RemoveMode.KeepAllData);
            await Task.WhenAny(removeTask, Task.Delay(TimeSpan.FromSeconds(2)));

            try
            {
                var fastResumePath = _engine.Settings.GetFastResumePath(oldTempMgr.InfoHashes);
                if (File.Exists(fastResumePath)) File.Delete(fastResumePath);
            }
            catch
            {
                // Ignore best-effort fastresume cleanup before migrated hash check
            }

            TryMoveDirectoryContents(oldTempDir, saveDirectory);

            var newManager = await AddDownloadInternalAsync(magnet, infoHex, displayName, saveDirectory, startImmediately: false);

            if (wasActiveStream && _activeMediaSessionCts != null && !string.IsNullOrWhiteSpace(activeFilePath) && newManager.HasMetadata)
            {
                var matchingFile = newManager.Files.FirstOrDefault(
                    f => string.Equals(f.Path, activeFilePath, StringComparison.OrdinalIgnoreCase));
                if (matchingFile != null)
                {
                    var req = await EnsureStreamingPickerAsync(newManager, infoHex, CancellationToken.None);
                    foreach (var f in newManager.Files)
                    {
                        await newManager.SetFilePriorityAsync(
                            f,
                            ReferenceEquals(f, matchingFile) ? Priority.Highest : Priority.Normal);
                    }
                    req.ConfigureTarget(matchingFile, IsContainerWithTailIndex(matchingFile.Path));
                    if (oldCursor > matchingFile.StartPieceIndex && newManager.Torrent != null && matchingFile.Length > 0)
                    {
                        var byteOffset = Math.Max(0, (long)oldCursor * newManager.Torrent.PieceLength - matchingFile.OffsetInTorrent);
                        req.SeekToPosition(matchingFile, byteOffset);
                    }

                    _activeStreamManager = newManager;
                    _activeStreamFile = matchingFile;
                    _mediaHttpServer.CompleteMigration(
                        oldTempMgr,
                        newManager,
                        oldFile => newManager.Files.FirstOrDefault(f => string.Equals(f.Path, oldFile.Path, StringComparison.OrdinalIgnoreCase)),
                        f => ReferenceEquals(f, matchingFile) ? req : null);
                }
                else
                {
                    _mediaHttpServer.CancelMigration(oldTempMgr);
                }
            }
            else
            {
                _mediaHttpServer.CancelMigration(oldTempMgr);
            }

            if (newManager.State is TorrentState.Stopped or TorrentState.Paused)
                await StartAndAnnounceAsync(newManager);

            ClearPausedDownloadState(infoHex, "Starting", forceSave: true);
            return FindDownloadViewModel(infoHex)!;
        }
        catch
        {
            if (oldTempMgr != null)
                _mediaHttpServer.CancelMigration(oldTempMgr);
            throw;
        }
        finally
        {
            _streamLock.Release();
        }
    }

    private static void TryMoveDirectoryContents(string? sourceDir, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
            return;

        try
        {
            foreach (var srcFile in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var rel = Path.GetRelativePath(sourceDir, srcFile);
                    var dstFile = Path.Combine(targetDir, rel);
                    var dstParent = Path.GetDirectoryName(dstFile);
                    if (!string.IsNullOrWhiteSpace(dstParent))
                        Directory.CreateDirectory(dstParent);
                    if (!File.Exists(dstFile))
                        File.Move(srcFile, dstFile);
                }
                catch
                {
                    // Skip transient file lock best effort
                }
            }
            Directory.Delete(sourceDir, recursive: true);
        }
        catch
        {
            // Non-fatal temp folder cleanup
        }
    }

    private async Task<TorrentManager> AddDownloadInternalAsync(
        MagnetLink magnet,
        string id,
        string displayName,
        string saveDirectory,
        bool startImmediately)
    {
        var allTrackers = CollectAllTrackerUrls(magnet);
        var seedMagnet = CreateSeedMagnet(magnet, allTrackers);
        var fullEnriched = new MagnetLink(magnet.InfoHashes, magnet.Name, allTrackers, magnet.Webseeds, magnet.Size);
        var manager = FindManagerByInfoHashes(seedMagnet.InfoHashes);
        if (manager == null)
        {
            manager = await _engine.AddAsync(seedMagnet, saveDirectory, CreateHighSpeedTorrentSettings());
        }

        await AttachAllTrackerTiersAsync(manager, allTrackers);
        _downloadManagers[id] = manager;

        var existingVm = Downloads.FirstOrDefault(d => d.Id == id);
        if (existingVm == null)
        {
            var vm = new DownloadItemViewModel
            {
                Id = id,
                Name = displayName,
                MagnetUri = fullEnriched.ToV1String(),
                SaveDirectory = saveDirectory,
                StateText = startImmediately ? "Starting" : "Paused",
                EtaText = startImmediately ? "∞" : "Paused",
                IsPaused = !startImmediately
            };
            RunOnUiThread(() => Downloads.Insert(0, vm));
        }

        if (startImmediately && manager.State is TorrentState.Stopped or TorrentState.Paused)
        {
            await StartAndAnnounceAsync(manager);
        }

        return manager;
    }

    private async Task<TorrentManager> AddTorrentDownloadInternalAsync(
        Torrent torrent,
        string cachedTorrentFilePath,
        string id,
        string displayName,
        string saveDirectory,
        bool startImmediately)
    {
        var allTrackers = CollectAllTrackerUrls(torrent);
        var manager = FindManagerByInfoHashes(torrent.InfoHashes);
        if (manager == null)
        {
            manager = await _engine.AddAsync(torrent, saveDirectory, CreateHighSpeedTorrentSettings());
        }

        await AttachAllTrackerTiersAsync(manager, allTrackers);
        _downloadManagers[id] = manager;

        var enrichedMagnet = new MagnetLink(torrent.InfoHashes, torrent.Name, allTrackers, null, torrent.Size).ToV1String();
        var existingVm = Downloads.FirstOrDefault(d => d.Id == id);
        if (existingVm == null)
        {
            var vm = new DownloadItemViewModel
            {
                Id = id,
                Name = displayName,
                MagnetUri = enrichedMagnet,
                TorrentFilePath = cachedTorrentFilePath,
                SaveDirectory = saveDirectory,
                StateText = startImmediately ? "Starting" : "Paused",
                EtaText = startImmediately ? "∞" : "Paused",
                SizeText = $"0.0 B / {SearchService.HumanizeSize(torrent.Size)}",
                TotalBytes = torrent.Size,
                CanPlay = torrent.Files.Any(f => IsStreamableMediaFile(f.Path)),
                IsPaused = !startImmediately
            };
            RunOnUiThread(() => Downloads.Insert(0, vm));
        }

        if (startImmediately && manager.State is TorrentState.Stopped or TorrentState.Paused)
        {
            await StartAndAnnounceAsync(manager);
        }

        return manager;
    }

    private DownloadItemViewModel? FindDownloadViewModel(string id) =>
        Downloads.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    private void ClearPausedDownloadState(string id, string stateText, bool forceSave = false)
    {
        var changed = _pausedDownloadIds.Remove(id);
        var vm = FindDownloadViewModel(id);
        if (vm != null && (changed || vm.IsPaused))
        {
            RunOnUiThread(() =>
            {
                vm.IsPaused = false;
                vm.StateText = stateText;
            });
            changed = true;
        }
        if (changed || forceSave)
            SaveDownloadsManifest();
    }

    public async Task PauseDownloadAsync(string id)
    {
        _pausedDownloadIds.Add(id);
        var vm = FindDownloadViewModel(id);
        if (vm != null)
        {
            RunOnUiThread(() =>
            {
                vm.IsPaused = true;
                vm.StateText = "Paused";
                vm.EtaText = "Paused";
            });
        }
        if (!_downloadManagers.TryGetValue(id, out var manager)) return;
        if (!manager.HasMetadata)
            await manager.StopAsync(TimeSpan.FromSeconds(1));
        else
            await manager.PauseAsync();
        SaveDownloadsManifest();
    }

    public async Task ResumeDownloadAsync(string id)
    {
        _pausedDownloadIds.Remove(id);
        if (!_downloadManagers.TryGetValue(id, out var manager)) return;
        await StartAndAnnounceAsync(manager);
        ClearPausedDownloadState(id, "Resuming", forceSave: true);
    }

    public async Task PauseAllActiveDownloadsAsync()
    {
        foreach (var pair in _downloadManagers.ToList())
        {
            if (!_pausedDownloadIds.Contains(pair.Key) &&
                pair.Value.State is not (TorrentState.Paused or TorrentState.Stopped))
            {
                await PauseDownloadAsync(pair.Key);
            }
        }
    }

    public async Task ResumeAllDownloadsAsync()
    {
        foreach (var pair in _downloadManagers.ToList())
        {
            if (_pausedDownloadIds.Contains(pair.Key) ||
                pair.Value.State is TorrentState.Paused or TorrentState.Stopped)
            {
                if (!pair.Value.Complete)
                    await ResumeDownloadAsync(pair.Key);
            }
        }
    }

    public IReadOnlyList<DownloadFileItem> GetDownloadFiles(string id)
    {
        if (!_downloadManagers.TryGetValue(id, out var mgr) || !mgr.HasMetadata)
            return Array.Empty<DownloadFileItem>();

        return mgr.Files
            .Select((f, idx) => new DownloadFileItem
            {
                DownloadId = id,
                FileIndex = idx,
                RelativePath = f.Path,
                SizeFormatted = SearchService.HumanizeSize(f.Length),
                ProgressPct = Math.Round(f.BitField.PercentComplete, 1),
                IsIncluded = f.Priority != Priority.DoNotDownload
            })
            .ToList();
    }

    public async Task SetDownloadFileIncludedAsync(string id, int fileIndex, bool include)
    {
        if (!_downloadManagers.TryGetValue(id, out var mgr) || !mgr.HasMetadata)
            return;
        if (fileIndex < 0 || fileIndex >= mgr.Files.Count)
            return;

        await mgr.SetFilePriorityAsync(mgr.Files[fileIndex], include ? Priority.Normal : Priority.DoNotDownload);
        var vm = FindDownloadViewModel(id);
        if (vm != null)
            RunOnUiThread(() => ApplyDownloadMetricsToViewModel(vm, mgr));
    }

    public async Task SetAllDownloadFilesIncludedAsync(string id, bool include)
    {
        if (!_downloadManagers.TryGetValue(id, out var mgr) || !mgr.HasMetadata)
            return;

        var priority = include ? Priority.Normal : Priority.DoNotDownload;
        foreach (var file in mgr.Files)
            await mgr.SetFilePriorityAsync(file, priority);

        var vm = FindDownloadViewModel(id);
        if (vm != null)
        {
            RunOnUiThread(() =>
            {
                foreach (var item in vm.Files)
                    item.IsIncluded = include;
                ApplyDownloadMetricsToViewModel(vm, mgr);
            });
        }
    }

    public async Task RefreshDownloadDetailsAsync(string id)
    {
        if (!_downloadManagers.TryGetValue(id, out var mgr)) return;
        var vm = FindDownloadViewModel(id);
        if (vm == null) return;

        List<PeerId>? connectedPeers = null;
        try
        {
            connectedPeers = await mgr.GetPeersAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient peer snapshot errors
        }

        RunOnUiThread(() =>
        {
            SyncDownloadFilesToViewModel(vm, mgr);
            SyncDownloadTrackersToViewModel(vm, mgr);
            if (connectedPeers != null)
                SyncDownloadPeersToViewModel(vm, mgr, connectedPeers);
        });
    }

    public async Task ReannounceTrackersAsync(string id)
    {
        if (!_downloadManagers.TryGetValue(id, out var mgr)) return;
        TriggerPeerDiscovery(mgr);
        await RefreshDownloadDetailsAsync(id);
    }

    private static void SyncDownloadFilesToViewModel(DownloadItemViewModel vm, TorrentManager mgr)
    {
        if (!mgr.HasMetadata || mgr.Files.Count == 0) return;
        if (vm.Files.Count != mgr.Files.Count)
        {
            vm.Files.Clear();
            for (var i = 0; i < mgr.Files.Count; i++)
            {
                var f = mgr.Files[i];
                vm.Files.Add(new DownloadFileItem
                {
                    DownloadId = vm.Id,
                    FileIndex = i,
                    RelativePath = f.Path,
                    SizeFormatted = SearchService.HumanizeSize(f.Length),
                    ProgressPct = Math.Round(f.BitField.PercentComplete, 1),
                    IsIncluded = f.Priority != Priority.DoNotDownload
                });
            }
            vm.NotifyFilesCountChanged();
        }
        else
        {
            for (var i = 0; i < mgr.Files.Count; i++)
            {
                vm.Files[i].ProgressPct = Math.Round(mgr.Files[i].BitField.PercentComplete, 1);
                vm.Files[i].IsIncluded = mgr.Files[i].Priority != Priority.DoNotDownload;
            }
        }
    }

    private static void SyncDownloadPeersToViewModel(DownloadItemViewModel vm, TorrentManager mgr, IReadOnlyList<PeerId> connectedPeers)
    {
        var seeders = mgr.Peers.Seeds;
        var leechers = mgr.Peers.Leechs;
        var available = mgr.Peers.Available;
        var connectedSeeders = connectedPeers.Count(p => p.IsSeeder);
        var totalConnected = connectedPeers.Count;
        var effectiveSeeders = Math.Max(seeders, connectedSeeders);
        var effectiveSwarm = Math.Max(1, effectiveSeeders + Math.Max(leechers, totalConnected - connectedSeeders));

        vm.ConnectedPeerCount = totalConnected;
        vm.SeederRatioPct = totalConnected > 0 || seeders > 0
            ? Math.Round(Math.Clamp((double)effectiveSeeders / effectiveSwarm * 100.0, 0, 100), 1)
            : 0;
        vm.PeerMapSummary = $"Connected: {totalConnected} ({connectedSeeders} seeders) · Swarm Seeds: {seeders} · Leechers: {leechers} · Known: {available}";

        vm.Peers.Clear();
        foreach (var peer in connectedPeers
                     .OrderByDescending(p => p.Monitor.DownloadRate)
                     .ThenByDescending(p => p.IsSeeder)
                     .ThenByDescending(p => p.BitField.PercentComplete))
        {
            var endpoint = peer.Uri?.Authority ?? peer.Uri?.ToString() ?? "Unknown";
            var client = string.IsNullOrWhiteSpace(peer.ClientApp.Client.ToString())
                ? "Unknown"
                : peer.ClientApp.ShortId;
            var clientDisplay = !string.IsNullOrWhiteSpace(peer.ClientApp.Client.ToString()) && peer.ClientApp.Client.ToString() != "Unknown"
                ? peer.ClientApp.Client.ToString()
                : client;

            vm.Peers.Add(new DownloadPeerItem(
                Endpoint: endpoint,
                Client: clientDisplay,
                Role: peer.IsSeeder ? "Seeder" : "Leecher",
                IsSeeder: peer.IsSeeder,
                ProgressLabel: $"{peer.BitField.PercentComplete:0.0}%",
                DownloadRateText: $"↓ {HumanizeBytesZeroSafe(peer.Monitor.DownloadRate)}/s",
                UploadRateText: $"↑ {HumanizeBytesZeroSafe(peer.Monitor.UploadRate)}/s",
                Direction: peer.ConnectionDirection.ToString()));
        }
    }

    private static void SyncDownloadTrackersToViewModel(DownloadItemViewModel vm, TorrentManager mgr)
    {
        var list = new List<DownloadTrackerItem>();
        foreach (var tier in mgr.TrackerManager.Tiers)
        {
            foreach (var tr in tier.Trackers)
            {
                var statusStr = tr.Status.ToString();
                var isWorking = tr.Status == MonoTorrent.Trackers.TrackerState.Ok;
                var isError = tr.Status is MonoTorrent.Trackers.TrackerState.InvalidResponse or MonoTorrent.Trackers.TrackerState.Offline;
                var lastAnnounce = tr.TimeSinceLastAnnounce > TimeSpan.FromDays(365)
                    ? "Pending"
                    : tr.TimeSinceLastAnnounce.TotalSeconds < 60
                        ? $"{(int)tr.TimeSinceLastAnnounce.TotalSeconds}s ago"
                        : $"{(int)tr.TimeSinceLastAnnounce.TotalMinutes}m ago";
                var msg = !string.IsNullOrWhiteSpace(tr.FailureMessage)
                    ? tr.FailureMessage
                    : tr.WarningMessage ?? string.Empty;

                list.Add(new DownloadTrackerItem(
                    Url: tr.Uri.AbsoluteUri,
                    Status: statusStr,
                    IsWorking: isWorking,
                    IsError: isError,
                    LastAnnounceText: lastAnnounce,
                    Message: msg));
            }
        }

        vm.TrackerCount = list.Count;
        vm.Trackers.Clear();
        foreach (var item in list.OrderByDescending(t => t.IsWorking).ThenBy(t => t.IsError).ThenBy(t => t.Url))
            vm.Trackers.Add(item);
    }

    private void ApplyDownloadMetricsToViewModel(DownloadItemViewModel vm, TorrentManager mgr)
    {
        var realName = mgr.Torrent?.Name;
        if (!string.IsNullOrWhiteSpace(realName) && vm.Name != realName && vm.Name.Length < 45)
            vm.Name = realName;
        else if (!string.IsNullOrWhiteSpace(realName) && vm.Name == vm.Id)
            vm.Name = realName;

        var selectedStats = ComputeSelectedTransferStats(mgr);
        vm.ProgressPct = selectedStats.ProgressPct;
        vm.IsComplete = selectedStats.HasSelectedFiles && selectedStats.IsComplete;
        var isUserPaused = _pausedDownloadIds.Contains(vm.Id);
        vm.IsPaused = isUserPaused || mgr.State is TorrentState.Paused or TorrentState.Stopped;
        vm.IsError = mgr.State == TorrentState.Error;
        vm.StateText = !selectedStats.HasSelectedFiles && mgr.HasMetadata
            ? "Skipped (0 files)"
            : mgr.State switch
            {
                TorrentState.Metadata => isUserPaused ? "Paused" : "Fetching Metadata",
                TorrentState.Hashing => "Checking",
                TorrentState.Downloading => vm.IsComplete ? "Completed" : "Downloading",
                TorrentState.Seeding => "Completed · Seeding",
                TorrentState.Paused => "Paused",
                TorrentState.Stopped => vm.IsComplete ? "Completed" : (isUserPaused ? "Paused" : "Stopped"),
                TorrentState.Error => $"Error: {mgr.Error?.Reason}",
                _ => isUserPaused ? "Paused" : mgr.State.ToString()
            };

        vm.TotalBytes = selectedStats.TotalBytes;
        vm.DownloadedBytes = selectedStats.DownloadedBytes;
        vm.DownloadRateBytes = mgr.Monitor.DownloadRate;
        vm.UploadRateBytes = mgr.Monitor.UploadRate;
        vm.SizeText = !selectedStats.HasSelectedFiles && mgr.HasMetadata
            ? "0 B / 0 B selected"
            : selectedStats.TotalBytes > 0
                ? $"{HumanizeBytesZeroSafe(selectedStats.DownloadedBytes)} / {HumanizeBytesZeroSafe(selectedStats.TotalBytes)}"
                : "Metadata pending…";

        vm.SpeedText = $"↓ {HumanizeBytesZeroSafe(mgr.Monitor.DownloadRate)}/s  ·  ↑ {HumanizeBytesZeroSafe(mgr.Monitor.UploadRate)}/s";
        vm.EtaText = !selectedStats.HasSelectedFiles && mgr.HasMetadata
            ? "—"
            : FormatEta(Math.Max(0, selectedStats.TotalBytes - selectedStats.DownloadedBytes), mgr.Monitor.DownloadRate, vm.IsComplete, vm.IsPaused);
        vm.PeersText = $"Seeds: {mgr.Peers.Seeds} · Peers: {mgr.OpenConnections}";
        vm.CanPlay = mgr.HasMetadata && mgr.Files.Any(f => IsStreamableMediaFile(f.Path));
        vm.TrackerCount = mgr.TrackerManager.Tiers.Sum(t => t.Trackers.Count);
        vm.ConnectedPeerCount = mgr.OpenConnections;
    }

    public string? GetPrimaryDownloadedPath(string id)
    {
        if (!_downloadManagers.TryGetValue(id, out var mgr))
            return FindDownloadViewModel(id)?.SaveDirectory;

        if (mgr.HasMetadata && mgr.Files.Count > 0)
        {
            var firstExisting = mgr.Files
                .OrderByDescending(f => f.Length)
                .Select(f =>
                    !string.IsNullOrEmpty(f.DownloadCompleteFullPath) && File.Exists(f.DownloadCompleteFullPath) ? f.DownloadCompleteFullPath :
                    !string.IsNullOrEmpty(f.FullPath) && File.Exists(f.FullPath) ? f.FullPath :
                    !string.IsNullOrEmpty(f.DownloadIncompleteFullPath) && File.Exists(f.DownloadIncompleteFullPath) ? f.DownloadIncompleteFullPath :
                    null)
                .FirstOrDefault(p => p != null);
            if (firstExisting != null)
                return firstExisting;
        }

        return FindDownloadViewModel(id)?.SaveDirectory ?? mgr.ContainingDirectory;
    }

    public async Task RemoveDownloadAsync(string id, bool deleteData)
    {
        _pausedDownloadIds.Remove(id);
        if (_downloadManagers.TryGetValue(id, out var manager))
        {
            try
            {
                await manager.StopAsync(TimeSpan.FromSeconds(1));
                await _engine.RemoveAsync(
                    manager,
                    deleteData ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly);
            }
            catch (Exception ex)
            {
                EngineError?.Invoke($"Could not remove download cleanly: {ex.Message}");
            }
            _downloadManagers.Remove(id);
            _streamRequesters.Remove(id);
        }

        var vm = FindDownloadViewModel(id);
        if (vm != null)
        {
            RunOnUiThread(() => Downloads.Remove(vm));
        }
        SaveDownloadsManifest();
    }

    public async Task<ActiveStreamHandle?> StartStreamAsync(
        string magnetUri,
        string? title,
        Func<IReadOnlyList<MediaFileOption>, Task<MediaFileOption?>> pickMediaFile,
        int? preferredFileIndex = null,
        CancellationToken ct = default)
    {
        if (!MagnetLink.TryParse(magnetUri, out var magnet))
            throw new ArgumentException("Invalid magnet:? URI.");

        await _streamLock.WaitAsync(ct);
        var lockHeld = true;
        var myGeneration = Interlocked.Increment(ref _streamGeneration);
        try
        {
            await DisposeHttpStreamsOnlyAsync();

            var infoHex = magnet.InfoHashes.V1OrV2.ToHex();
            var existingDownload = _downloadManagers.Values.FirstOrDefault(
                m => string.Equals(m.InfoHashes.V1OrV2.ToHex(), infoHex, StringComparison.OrdinalIgnoreCase));
            var existingId = existingDownload != null
                ? (_downloadManagers.FirstOrDefault(kvp => ReferenceEquals(kvp.Value, existingDownload)).Key ?? infoHex)
                : null;
            var wasExistingPaused = existingId != null &&
                (_pausedDownloadIds.Contains(existingId) || existingDownload!.State is TorrentState.Paused or TorrentState.Stopped);

            TorrentManager manager;
            FastStreamingPieceRequester? requester = null;
            bool isTemp = false;

            if (existingDownload != null)
            {
                if (_tempStreamManager != null && _tempStreamManager != existingDownload)
                    await DisposeTempStreamManagerAsync();

                manager = existingDownload;
                if (!manager.HasMetadata && manager.State is TorrentState.Stopped or TorrentState.Paused)
                {
                    if (existingId != null)
                        ClearPausedDownloadState(existingId, "Fetching Metadata");
                    requester = await EnsureStreamingPickerAsync(manager, infoHex, ct);
                    await StartAndAnnounceAsync(manager);
                    if (existingId != null)
                        ClearPausedDownloadState(existingId, "Fetching Metadata");
                }
            }
            else if (_tempStreamManager != null &&
                     string.Equals(_tempStreamManager.InfoHashes.V1OrV2.ToHex(), infoHex, StringComparison.OrdinalIgnoreCase))
            {
                manager = _tempStreamManager;
                isTemp = true;
                if (!manager.HasMetadata && manager.State is TorrentState.Stopped or TorrentState.Paused)
                    await StartAndAnnounceAsync(manager);
            }
            else
            {
                await DisposeTempStreamManagerAsync();
                var dir = Path.Combine(_streamTempRoot, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{infoHex[..8]}");
                Directory.CreateDirectory(dir);
                _tempStreamDir = dir;
                var allTrackers = CollectAllTrackerUrls(magnet);
                var seedMagnet = CreateSeedMagnet(magnet, allTrackers);
                manager = await _engine.AddAsync(seedMagnet, dir, CreateHighSpeedTorrentSettings());
                _tempStreamManager = manager;
                isTemp = true;
                await AttachAllTrackerTiersAsync(manager, allTrackers);
                if (!manager.HasMetadata)
                {
                    // Install streaming picker before starting so we don't have to stop, disconnect all
                    // peers, swap pickers, and re-announce once metadata arrives.
                    requester = await EnsureStreamingPickerAsync(manager, infoHex, ct);
                    await StartAndAnnounceAsync(manager);
                }
            }

            _activeStreamManager = manager;
            ActiveStreamTitle = !string.IsNullOrWhiteSpace(title) ? title! : (manager.Torrent?.Name ?? infoHex);

            try
            {
                if (!manager.HasMetadata)
                {
                    await WaitForMetadataWithTimeoutAsync(manager, StreamMetadataTimeout, ct);
                }

                var indexedFiles = manager.Files
                    .Select((f, idx) => (File: f, Index: idx))
                    .ToList();

                var mediaOptions = indexedFiles
                    .Where(x => IsStreamableMediaFile(x.File.Path))
                    .OrderByDescending(x => IsVideoFile(x.File.Path))
                    .ThenBy(x => IsSampleFile(x.File.Path) ? 1 : 0)
                    .ThenBy(x => x.File.Path.Replace('\\', '/'), NaturalPathComparer.Instance)
                    .Select(x => new MediaFileOption
                    {
                        FileIndex = x.Index,
                        Name = Path.GetFileName(x.File.Path),
                        RelativePath = x.File.Path.Replace('\\', '/'),
                        Length = x.File.Length,
                        SizeFormatted = SearchService.HumanizeSize(x.File.Length),
                        IsVideo = IsVideoFile(x.File.Path)
                    })
                    .ToList();

                if (mediaOptions.Count == 0)
                {
                    _activeStreamManager = null;
                    _activeStreamFile = null;
                    if (isTemp) await DisposeTempStreamManagerAsync();
                    return null;
                }

                MediaFileOption? chosenOption;
                if (preferredFileIndex.HasValue)
                {
                    chosenOption = mediaOptions.FirstOrDefault(m => m.FileIndex == preferredFileIndex.Value) ?? mediaOptions[0];
                }
                else if (mediaOptions.Count == 1)
                {
                    chosenOption = mediaOptions[0];
                }
                else
                {
                    lockHeld = false;
                    _streamLock.Release();
                    try
                    {
                        chosenOption = await pickMediaFile(mediaOptions);
                    }
                    finally
                    {
                        await _streamLock.WaitAsync(CancellationToken.None);
                        lockHeld = true;
                    }

                    ct.ThrowIfCancellationRequested();
                    if (myGeneration != Interlocked.Read(ref _streamGeneration))
                        throw new OperationCanceledException(ct);
                    if (chosenOption == null)
                        throw new OperationCanceledException();

                    var promotedDownload = _downloadManagers.Values.FirstOrDefault(
                        m => string.Equals(m.InfoHashes.V1OrV2.ToHex(), infoHex, StringComparison.OrdinalIgnoreCase));
                    if (promotedDownload != null)
                    {
                        manager = promotedDownload;
                        isTemp = false;
                        existingDownload = promotedDownload;
                        existingId = _downloadManagers.FirstOrDefault(kvp => ReferenceEquals(kvp.Value, promotedDownload)).Key ?? infoHex;
                        _activeStreamManager = manager;
                        indexedFiles = manager.Files.Select((f, idx) => (File: f, Index: idx)).ToList();
                    }
                    else if (!ReferenceEquals(manager, _tempStreamManager))
                    {
                        throw new OperationCanceledException(ct);
                    }
                }

                var targetFile = manager.Files[chosenOption.FileIndex];
                _activeStreamFile = targetFile;
                ActiveStreamTitle = !string.IsNullOrWhiteSpace(title) ? title! : (manager.Torrent?.Name ?? chosenOption.Name);

                _activeMediaSessionCts = new CancellationTokenSource();
                var sessionToken = _activeMediaSessionCts.Token;

                string streamUri;
                if (targetFile.BitField.PercentComplete >= 100.0 && File.Exists(targetFile.DownloadCompleteFullPath))
                {
                    await ApplyStreamPrioritiesAsync(manager, indexedFiles, chosenOption.FileIndex, targetFile, isTemp);
                    streamUri = new Uri(targetFile.DownloadCompleteFullPath).AbsoluteUri;
                }
                else
                {
                    if (!_streamRequesters.TryGetValue(infoHex, out requester))
                    {
                        requester = await EnsureStreamingPickerAsync(manager, infoHex, ct);
                    }

                    await ApplyStreamPrioritiesAsync(manager, indexedFiles, chosenOption.FileIndex, targetFile, isTemp);
                    var enableTailProbe = IsContainerWithTailIndex(targetFile.Path);
                    requester.ConfigureTarget(targetFile, enableTailProbe);
                    if (existingId != null)
                        _pausedDownloadIds.Remove(existingId);
                    if (manager.State is TorrentState.Stopped or TorrentState.Paused)
                        await StartAndAnnounceAsync(manager);
                    // Re-assert target after StartAsync in case MonoTorrent re-initialised the picker
                    requester.ConfigureTarget(targetFile, enableTailProbe);
                    if (existingId != null)
                        ClearPausedDownloadState(existingId, "Streaming", forceSave: wasExistingPaused);

                    streamUri = _mediaHttpServer.Register(manager, targetFile, requester, sessionToken);
                    await WaitForInitialPieceWithTimeoutAsync(manager, targetFile, StreamInitialPieceTimeout, ct, requester);
                }

                var subtitleUris = new List<string>();
                var targetStem = Path.GetFileNameWithoutExtension(targetFile.Path);
                var singleVideoTorrent = mediaOptions.Count <= 1;
                var candidateSubs = indexedFiles
                    .Where(x => IsSubtitleFile(x.File.Path) && x.File.Length <= 2_000_000)
                    .Where(x => singleVideoTorrent ||
                        x.File.BitField.PercentComplete >= 100.0 ||
                        Path.GetFileNameWithoutExtension(x.File.Path).StartsWith(targetStem, StringComparison.OrdinalIgnoreCase))
                    .Take(5);
                foreach (var sub in candidateSubs)
                {
                    try
                    {
                        if (sub.File.BitField.PercentComplete >= 100.0 && File.Exists(sub.File.DownloadCompleteFullPath))
                        {
                            subtitleUris.Add(new Uri(sub.File.DownloadCompleteFullPath).AbsoluteUri);
                        }
                        else
                        {
                            subtitleUris.Add(_mediaHttpServer.Register(manager, sub.File, requester: null, sessionToken));
                        }
                    }
                    catch
                    {
                        // Non-fatal if companion subtitle stream fails
                    }
                }

                return new ActiveStreamHandle(
                    ActiveStreamTitle,
                    streamUri,
                    chosenOption,
                    mediaOptions,
                    subtitleUris,
                    manager,
                    isTemp,
                    BuildEnrichedMagnetUri(manager));
            }
            catch
            {
                if (myGeneration == Interlocked.Read(ref _streamGeneration))
                {
                    await DisposeHttpStreamsOnlyAsync();
                    _activeStreamManager = null;
                    _activeStreamFile = null;
                    if (isTemp)
                    {
                        ActiveStreamTitle = string.Empty;
                        await DisposeTempStreamManagerAsync();
                    }
                    else if (wasExistingPaused && existingId != null)
                    {
                        try
                        {
                            await PauseDownloadAsync(existingId);
                        }
                        catch
                        {
                            // Best-effort restore paused state when streaming aborts before starting
                        }
                    }
                }
                throw;
            }
        }
        finally
        {
            if (lockHeld)
                _streamLock.Release();
        }
    }

    public async Task<ActiveStreamHandle?> OpenDownloadInPlayerAsync(
        string id,
        Func<IReadOnlyList<MediaFileOption>, Task<MediaFileOption?>> pickMediaFile,
        CancellationToken ct = default)
    {
        if (!_downloadManagers.TryGetValue(id, out var manager)) return null;
        var magnetUri = FindDownloadViewModel(id)?.MagnetUri is { Length: > 0 } saved
            ? saved
            : BuildEnrichedMagnetUri(manager);
        return await StartStreamAsync(magnetUri, manager.Name, pickMediaFile, ct: ct);
    }

    private static bool IsContainerWithTailIndex(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov";

    private static bool IsSampleFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Equals("sample", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".sample", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("-sample", StringComparison.OrdinalIgnoreCase) ||
               name.Contains(" sample", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Natural alphanumeric comparer so multi-file packs sort as S01E01, S01E02, ..., S01E09, S01E10
    /// instead of by file size or lexicographic ASCII order.
    /// </summary>
    internal sealed class NaturalPathComparer : IComparer<string>
    {
        public static readonly NaturalPathComparer Instance = new();

        public int Compare(string? a, string? b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;

            int ia = 0, ib = 0;
            while (ia < a.Length && ib < b.Length)
            {
                if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
                {
                    while (ia < a.Length && a[ia] == '0') ia++;
                    while (ib < b.Length && b[ib] == '0') ib++;

                    int startA = ia, startB = ib;
                    while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                    while (ib < b.Length && char.IsDigit(b[ib])) ib++;

                    int lenA = ia - startA, lenB = ib - startB;
                    if (lenA != lenB) return lenA.CompareTo(lenB);

                    for (var k = 0; k < lenA; k++)
                    {
                        var cmp = a[startA + k].CompareTo(b[startB + k]);
                        if (cmp != 0) return cmp;
                    }
                }
                else
                {
                    var cmp = char.ToUpperInvariant(a[ia]).CompareTo(char.ToUpperInvariant(b[ib]));
                    if (cmp != 0) return cmp;
                    ia++;
                    ib++;
                }
            }

            return a.Length.CompareTo(b.Length);
        }
    }

    private static async Task WaitForMetadataWithTimeoutAsync(TorrentManager manager, TimeSpan timeout, CancellationToken ct)
    {
        if (manager.HasMetadata) return;

        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        var nextNudge = Environment.TickCount64 + 12_000;
        while (!manager.HasMetadata)
        {
            ct.ThrowIfCancellationRequested();
            if (manager.State is TorrentState.Stopped or TorrentState.Error)
                throw new InvalidOperationException("Stream stopped before torrent metadata could be fetched.");

            var now = Environment.TickCount64;
            if (now >= deadline)
                throw new TimeoutException($"Could not load torrent metadata within {Math.Max(1, (int)timeout.TotalSeconds)}s — no active peers responded. Try Download Instead.");

            if (now >= nextNudge)
            {
                nextNudge = now + 12_000;
                if (manager.OpenConnections < 20)
                    TriggerPeerDiscovery(manager);
            }

            await Task.Delay(50, ct);
        }
    }

    private static async Task WaitForInitialPieceWithTimeoutAsync(
        TorrentManager manager,
        ITorrentManagerFile targetFile,
        TimeSpan timeout,
        CancellationToken ct,
        FastStreamingPieceRequester? requester = null)
    {
        var firstPiece = targetFile.StartPieceIndex;
        if (manager.Bitfield[firstPiece]) return;

        var startTicks = Environment.TickCount64;
        var baseDeadline = startTicks + (long)timeout.TotalMilliseconds;
        var allowActivityGrace = timeout >= TimeSpan.FromSeconds(5);
        var maxDeadline = allowActivityGrace ? baseDeadline + 25_000 : baseDeadline;
        var lastPartialBytes = requester?.GetPartialPieceBytes(firstPiece) ?? 0;
        var lastActivityTicks = startTicks;
        var nextNudge = startTicks + 10_000;

        while (!manager.Bitfield[firstPiece])
        {
            ct.ThrowIfCancellationRequested();
            if (manager.State is TorrentState.Stopped or TorrentState.Error)
                throw new InvalidOperationException("Stream stopped before the first media chunk could be downloaded.");

            var now = Environment.TickCount64;
            var partialBytes = requester?.GetPartialPieceBytes(firstPiece) ?? 0;
            if (partialBytes > lastPartialBytes || manager.Monitor.DownloadRate >= 25_000)
            {
                lastPartialBytes = Math.Max(lastPartialBytes, partialBytes);
                lastActivityTicks = now;
            }

            if (now >= baseDeadline)
            {
                var hasRecentBlockProgress = allowActivityGrace &&
                    (lastPartialBytes > 0 || manager.Monitor.DownloadRate >= 25_000) &&
                    (now - lastActivityTicks <= 12_000) &&
                    now < maxDeadline;
                if (!hasRecentBlockProgress)
                    throw new TimeoutException($"Stream timed out after {Math.Max(1, (int)Math.Round((now - startTicks) / 1000.0))}s waiting for the first video chunk (no active seeders). Try Download Instead.");
            }

            if (now >= nextNudge)
            {
                nextNudge = now + 10_000;
                if (manager.OpenConnections < 15)
                    TriggerPeerDiscovery(manager);
            }

            await Task.Delay(50, ct);
        }
    }

    public async Task StopActiveStreamAsync()
    {
        await _streamLock.WaitAsync();
        try
        {
            Interlocked.Increment(ref _streamGeneration);
            await DisposeHttpStreamsOnlyAsync();
            await DisposeTempStreamManagerAsync();
            _activeStreamManager = null;
            _activeStreamFile = null;
            ActiveStreamTitle = string.Empty;
        }
        finally
        {
            _streamLock.Release();
        }
    }

    private Task DisposeHttpStreamsOnlyAsync()
    {
        try
        {
            _activeMediaSessionCts?.Cancel();
            _activeMediaSessionCts?.Dispose();
        }
        catch
        {
            // Ignore cancellation race
        }
        _activeMediaSessionCts = null;
        _mediaHttpServer.ClearRoutes();
        return Task.CompletedTask;
    }

    private static async Task StopManagerBoundedAsync(TorrentManager manager)
    {
        try
        {
            if (manager.State is TorrentState.Stopped)
                return;

            var stopTask = manager.StopAsync(TimeSpan.FromSeconds(1));
            await Task.WhenAny(stopTask, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort bounded stop
        }
    }

    private async Task DisposeTempStreamManagerAsync()
    {
        if (_tempStreamManager != null)
        {
            var mgr = _tempStreamManager;
            _tempStreamManager = null;
            _streamRequesters.Remove(mgr.InfoHashes.V1OrV2.ToHex());
            try
            {
                await StopManagerBoundedAsync(mgr);
                var removeTask = _engine.RemoveAsync(mgr, RemoveMode.CacheDataAndDownloadedData);
                await Task.WhenAny(removeTask, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            }
            catch
            {
                // Best effort cleanup
            }
        }

        if (!string.IsNullOrWhiteSpace(_tempStreamDir) && Directory.Exists(_tempStreamDir))
        {
            var dir = _tempStreamDir;
            _tempStreamDir = null;
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Transient file lock; cleanup best effort
            }
        }
    }

    private void PollStatsSafe()
    {
        if (_isDisposing) return;
        try
        {
            PostOnUiThread(() =>
            {
                if (_isDisposing) return;
                _pollTickCount++;
                var shouldReannounce = _pollTickCount % 60 == 0;
                foreach (var mgr in _engine.Torrents)
                {
                    if (shouldReannounce && !mgr.Complete && mgr.OpenConnections < 80 &&
                        mgr.State is TorrentState.Downloading or TorrentState.Metadata or TorrentState.FetchingHashes)
                    {
                        _ = mgr.TrackerManager.AnnounceAsync(CancellationToken.None);
                        _ = mgr.DhtAnnounceAsync();
                        _ = mgr.LocalPeerAnnounceAsync();
                    }
                }

                foreach (var vm in Downloads)
                {
                    if (!_downloadManagers.TryGetValue(vm.Id, out var mgr)) continue;

                    ApplyDownloadMetricsToViewModel(vm, mgr);

                    if (vm.IsFilesExpanded)
                    {
                        SyncDownloadFilesToViewModel(vm, mgr);
                        if (vm.IsTrackersTabActive)
                            SyncDownloadTrackersToViewModel(vm, mgr);
                        if (vm.IsPeersTabActive)
                        {
                            var capturedVm = vm;
                            var capturedMgr = mgr;
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    var peers = await capturedMgr.GetPeersAsync().ConfigureAwait(false);
                                    RunOnUiThread(() => SyncDownloadPeersToViewModel(capturedVm, capturedMgr, peers));
                                }
                                catch { }
                            });
                        }
                    }
                }

                AggregateStatsUpdated?.Invoke(GetAggregateStats());

                var activeMgr = _activeStreamManager ?? _tempStreamManager;
                if (activeMgr != null && !string.IsNullOrEmpty(ActiveStreamTitle))
                {
                    string label;
                    double pct;
                    var downRate = activeMgr.Monitor.DownloadRate;
                    var fileLen = _activeStreamFile?.Length ?? 0;
                    long pieceLen = activeMgr.Torrent?.PieceLength ?? 0;
                    long partialBytes = 0;
                    var waitingMetadata = !activeMgr.HasMetadata;
                    var waitingFirstPiece = !waitingMetadata && _activeStreamFile != null && !activeMgr.Bitfield[_activeStreamFile.StartPieceIndex];

                    if (waitingMetadata)
                    {
                        label = $"Connecting to P2P swarm… (Peers: {activeMgr.OpenConnections})";
                        pct = 0;
                    }
                    else if (waitingFirstPiece && _activeStreamFile != null)
                    {
                        var hex = activeMgr.InfoHashes.V1OrV2.ToHex();
                        if (_streamRequesters.TryGetValue(hex, out var req))
                            partialBytes = req.GetPartialPieceBytes(_activeStreamFile.StartPieceIndex);

                        var piecePct = pieceLen > 0 ? Math.Clamp((double)partialBytes / pieceLen * 100.0, 0, 99) : 0;
                        pct = Math.Max(Math.Clamp(_activeStreamFile.BitField.PercentComplete, 0, 99), piecePct);
                        label = $"Buffering first chunk ({pct:0}%)… ↓ {SearchService.HumanizeSize(downRate)}/s  ·  Peers: {activeMgr.OpenConnections}";
                    }
                    else
                    {
                        var filePct = _activeStreamFile?.BitField.PercentComplete ?? activeMgr.Progress;
                        label = $"↓ {SearchService.HumanizeSize(downRate)}/s  ·  Peers: {activeMgr.OpenConnections}  ·  {filePct:0.0}%";
                        pct = filePct;
                    }

                    ActiveStreamStatsUpdated?.Invoke(new StreamStatsSnapshot(
                        activeMgr.State.ToString(),
                        label,
                        activeMgr.OpenConnections,
                        pct,
                        DownloadRateBytesPerSec: downRate,
                        FileLengthBytes: fileLen,
                        InitialPieceDownloadedBytes: partialBytes,
                        InitialPieceLengthBytes: pieceLen,
                        IsWaitingForInitialPiece: waitingFirstPiece,
                        IsWaitingForMetadata: waitingMetadata));
                }
            });
        }
        catch
        {
            // Ignore dispatcher shutdown race
        }
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposing = true;
        if (_pollTimer != null)
        {
            await _pollTimer.DisposeAsync();
            _pollTimer = null;
        }

        await DisposeHttpStreamsOnlyAsync();
        await DisposeTempStreamManagerAsync();
        _activeStreamManager = null;
        _activeStreamFile = null;
        await _mediaHttpServer.DisposeAsync();

        try
        {
            SaveDownloadsManifest();
            await Task.WhenAll(_engine.Torrents.Select(StopManagerBoundedAsync)).ConfigureAwait(false);
            var stopAllTask = _engine.StopAllAsync();
            await Task.WhenAny(stopAllTask, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            await Task.WhenAny(Task.Run(() => { try { _engine.Dispose(); } catch { } }), Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        }
        catch
        {
            // Ignore shutdown errors
        }
    }
}
