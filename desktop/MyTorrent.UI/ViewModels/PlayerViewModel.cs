using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyTorrent.Models;
using MyTorrent.Services;

namespace MyTorrent.UI.ViewModels;

public sealed record TrackOption(int Id, string Name);

public sealed partial class PlayerViewModel : ObservableObject
{
    private Func<Task>? _onStopRequested;
    private Func<int, Task>? _onSelectEpisode;
    private Func<Task<bool>>? _onSaveToDownloads;
    private Action<double, double>? _onPlaybackProgress;
    private int _stopExecuted;
    private TaskCompletionSource<MediaFileOption?>? _filePickerTcs;
    private List<MediaFileOption> _allFilePickerOptions = new();
    private const long MidPlaybackBufferDelayMs = 1000;
    private long _midBufferStallStartTicks;

    [ObservableProperty] private string _title = "MyTorrent Player";
    [ObservableProperty] private string _streamStatsText = "Connecting…";
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _isBuffering = true;
    [ObservableProperty] private bool _isMidPlaybackBuffering;
    [ObservableProperty] private string _bufferingLabel = "Connecting to swarm…";
    [ObservableProperty] private int _bufferingPercent;
    [ObservableProperty] private bool _isHudVisible = true;
    [ObservableProperty] private string _osdMessage = string.Empty;
    [ObservableProperty] private bool _isOsdVisible;

    [ObservableProperty] private double _positionMs;
    [ObservableProperty] private double _durationMs = 1;
    [ObservableProperty] private string _elapsedText = "00:00";
    [ObservableProperty] private string _durationText = "00:00";
    [ObservableProperty] private bool _showRemainingTime;
    [ObservableProperty] private double _bufferedFraction; // 0..1 downloaded & verified (consumable) ahead of playhead
    [ObservableProperty] private double _bufferedProgressFraction; // 0..1 incl. bytes of the piece still downloading (light segment)

    [ObservableProperty] private int _volume = 100;
    [ObservableProperty] private bool _isMuted;
    [ObservableProperty] private float _playbackRate = 1.0f;
    [ObservableProperty] private float _brightness = 1.0f;
    [ObservableProperty] private bool _isFullscreen;

    [ObservableProperty] private bool _isTemporaryStream;
    [ObservableProperty] private bool _isSavingToDownloads;
    [ObservableProperty] private bool _isPlaylistDrawerOpen;
    [ObservableProperty] private bool _isShortcutsHelpOpen;
    [ObservableProperty] private int _currentFileIndex = -1;
    [ObservableProperty] private bool _isSeekHoverVisible;
    [ObservableProperty] private string _seekHoverText = "00:00";

    // In-player multi-file picker (shown right inside PlayerWindow after metadata arrives)
    [ObservableProperty] private bool _isFilePickerVisible;
    [ObservableProperty] private string _filePickerTitle = string.Empty;
    [ObservableProperty] private string _filePickerSubtitle = string.Empty;
    [ObservableProperty] private string _filePickerSearchQuery = string.Empty;
    [ObservableProperty] private bool _showFilePickerSearch;

    [ObservableProperty] private TrackOption? _selectedAudioTrack;
    [ObservableProperty] private TrackOption? _selectedSubtitleTrack;

    // Playback Context & Active Quality Badge
    [ObservableProperty] private StreamPlaybackContext? _playbackContext;
    [ObservableProperty] private string _activeQualityLabel = string.Empty;

    public ObservableCollection<MediaFileOption> Playlist { get; } = new();
    public ObservableCollection<MediaFileOption> FilePickerOptions { get; } = new();
    public ObservableCollection<TrackOption> AudioTracks { get; } = new();
    public ObservableCollection<TrackOption> SubtitleTracks { get; } = new();

    public bool HasStoppedStreamOnClose => Volatile.Read(ref _stopExecuted) > 0;
    public bool CanSaveToDownloads => IsTemporaryStream && !IsSavingToDownloads;
    public bool HasMultipleEpisodes => Playlist.Count > 1;
    public bool HasAudioTracks => AudioTracks.Count > 0;
    public bool HasSubtitleTracks => SubtitleTracks.Count > 0;
    public string PlaylistCountLabel => Playlist.Count == 1 ? "1 playable file" : $"{Playlist.Count} playable files";
    public string PlaybackRateBadge => $"{PlaybackRate:0.##}x";
    public bool IsPlaybackRateModified => Math.Abs(PlaybackRate - 1.0f) > 0.01f;
    public string DurationDisplayText => ShowRemainingTime && DurationMs > 1
        ? $"-{FormatTime((long)Math.Max(0, DurationMs - PositionMs))}"
        : DurationText;
    public string DurationToggleTooltip => ShowRemainingTime
        ? "Showing remaining time — click for total duration"
        : "Click to show remaining time";
    public string VolumeLabel => IsMuted ? "MUTED" : $"{Volume}%";
    public string PlayPauseIconKind => IsPlaying ? "pause" : "play";
    public string MuteIconKind => IsMuted || Volume == 0 ? "volume-x" : "volume-2";
    public string FullscreenIconKind => IsFullscreen ? "minimize-2" : "maximize-2";
    public bool IsBrightnessModified => Math.Abs(Brightness - 1.0f) > 0.01f;
    public string BrightnessBadgeText => $"Brightness {Math.Round(Brightness * 100)}%";
    public string MidPlaybackBufferingText => BufferingPercent > 0 ? $"Buffering… {BufferingPercent}%" : "Buffering…";
    public bool HasActiveQualityLabel => !string.IsNullOrWhiteSpace(ActiveQualityLabel);

    // Outbound commands/events for the libmpv host window
    public event Action? PlayPauseRequested;
    public event Action<long>? SeekRelativeRequested;
    public event Action<long>? SeekAbsoluteRequested;
    public event Action<int, bool>? VolumeChangedRequested;
    public event Action<float>? RateChangedRequested;
    public event Action<float>? BrightnessChangedRequested;
    public event Action<int>? AudioTrackSelectedRequested;
    public event Action<int>? SubtitleTrackSelectedRequested;
    public event Action? LoadExternalSubtitleRequested;
    public event Action<bool>? FullscreenChangedRequested;
    public event Action? CloseWindowRequested;
    public event Action? WakeHudRequested;

    partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayPauseIconKind));
    partial void OnIsMutedChanged(bool value)
    {
        OnPropertyChanged(nameof(MuteIconKind));
        OnPropertyChanged(nameof(VolumeLabel));
    }
    partial void OnVolumeChanged(int value)
    {
        OnPropertyChanged(nameof(MuteIconKind));
        OnPropertyChanged(nameof(VolumeLabel));
    }
    partial void OnPlaybackRateChanged(float value)
    {
        OnPropertyChanged(nameof(PlaybackRateBadge));
        OnPropertyChanged(nameof(IsPlaybackRateModified));
    }
    partial void OnPositionMsChanged(double value)
    {
        if (ShowRemainingTime)
            OnPropertyChanged(nameof(DurationDisplayText));
    }
    partial void OnDurationMsChanged(double value) => OnPropertyChanged(nameof(DurationDisplayText));
    partial void OnDurationTextChanged(string value) => OnPropertyChanged(nameof(DurationDisplayText));
    partial void OnShowRemainingTimeChanged(bool value)
    {
        OnPropertyChanged(nameof(DurationDisplayText));
        OnPropertyChanged(nameof(DurationToggleTooltip));
    }
    partial void OnBufferingPercentChanged(int value) => OnPropertyChanged(nameof(MidPlaybackBufferingText));
    partial void OnBrightnessChanged(float value)
    {
        OnPropertyChanged(nameof(IsBrightnessModified));
        OnPropertyChanged(nameof(BrightnessBadgeText));
    }
    partial void OnIsFullscreenChanged(bool value) => OnPropertyChanged(nameof(FullscreenIconKind));
    partial void OnIsTemporaryStreamChanged(bool value) => OnPropertyChanged(nameof(CanSaveToDownloads));
    partial void OnIsSavingToDownloadsChanged(bool value) => OnPropertyChanged(nameof(CanSaveToDownloads));
    partial void OnFilePickerSearchQueryChanged(string value) => RefreshFilteredFilePickerOptions();
    partial void OnActiveQualityLabelChanged(string value) => OnPropertyChanged(nameof(HasActiveQualityLabel));

    public void ConfigureCallbacks(
        Func<Task>? onStopRequested,
        Func<int, Task>? onSelectEpisode = null,
        Func<Task<bool>>? onSaveToDownloads = null,
        StreamPlaybackContext? playbackContext = null,
        Action<double, double>? onPlaybackProgress = null)
    {
        _onStopRequested = onStopRequested;
        _onSelectEpisode = onSelectEpisode;
        _onSaveToDownloads = onSaveToDownloads;
        _onPlaybackProgress = onPlaybackProgress;
        PlaybackContext = playbackContext;
        ActiveQualityLabel = playbackContext?.ActiveCandidate?.QualityLabel ?? string.Empty;
        Interlocked.Exchange(ref _stopExecuted, 0);
    }

    public void ReportPlaybackProgress(double positionSeconds, double durationSeconds)
    {
        _onPlaybackProgress?.Invoke(positionSeconds, durationSeconds);
    }

    public void ShowConnecting(string title)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "MyTorrent Player" : title;
        IsFilePickerVisible = false;
        IsPlaying = false;
        IsBuffering = true;
        _midBufferStallStartTicks = 0;
        IsMidPlaybackBuffering = false;
        PositionMs = 0;
        DurationMs = 1;
        ElapsedText = "00:00";
        DurationText = "00:00";
        BufferedFraction = 0;
        BufferedProgressFraction = 0;
        BufferingLabel = "Connecting to P2P swarm…";
        BufferingPercent = 0;
        StreamStatsText = "Connecting…";
        IsHudVisible = true;
    }

    public Task<MediaFileOption?> PickMediaFileAsync(
        string title,
        IReadOnlyList<MediaFileOption> options,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<MediaFileOption?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _filePickerTcs?.TrySetResult(null);
        _filePickerTcs = tcs;

        var reg = ct.Register(() =>
        {
            tcs.TrySetResult(null);
            RunOnUi(() => IsFilePickerVisible = false);
        });

        var list = options.ToList();
        var videoCount = list.Count(o => o.IsVideo);
        var audioCount = list.Count - videoCount;
        var summaryParts = new List<string>();
        if (videoCount > 0) summaryParts.Add($"{videoCount} {(videoCount == 1 ? "video" : "videos")}");
        if (audioCount > 0) summaryParts.Add($"{audioCount} {(audioCount == 1 ? "audio file" : "audio files")}");
        var subtitle = $"{string.Join(" · ", summaryParts)} detected — choose a file to start streaming";

        RunOnUi(() =>
        {
            _allFilePickerOptions = list;
            FilePickerTitle = string.IsNullOrWhiteSpace(title) ? Title : title;
            FilePickerSubtitle = subtitle;
            FilePickerSearchQuery = string.Empty;
            ShowFilePickerSearch = list.Count > 5;
            RefreshFilteredFilePickerOptions();
            IsBuffering = false;
            IsPlaylistDrawerOpen = false;
            IsHudVisible = true;
            IsFilePickerVisible = true;
        });

        return AwaitAndDisposeRegAsync(tcs.Task, reg);

        static async Task<MediaFileOption?> AwaitAndDisposeRegAsync(Task<MediaFileOption?> task, CancellationTokenRegistration r)
        {
            try { return await task; }
            finally { r.Dispose(); }
        }
    }

    private void RefreshFilteredFilePickerOptions()
    {
        var q = (FilePickerSearchQuery ?? string.Empty).Trim();
        FilePickerOptions.Clear();
        foreach (var opt in _allFilePickerOptions)
        {
            if (string.IsNullOrEmpty(q) ||
                opt.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                opt.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilePickerOptions.Add(opt);
            }
        }
    }

    [RelayCommand]
    private void SelectFilePickerOption(MediaFileOption? option)
    {
        if (option == null) return;
        IsFilePickerVisible = false;
        ShowConnecting($"Buffering {option.Name}…");
        _filePickerTcs?.TrySetResult(option);
        _filePickerTcs = null;
    }

    [RelayCommand]
    private void CancelFilePicker()
    {
        CancelActiveFilePicker();
        CloseWindowRequested?.Invoke();
    }

    public void CancelActiveFilePicker()
    {
        IsFilePickerVisible = false;
        _filePickerTcs?.TrySetResult(null);
        _filePickerTcs = null;
    }

    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    public void LoadStreamMetadata(
        string title,
        bool isTemporaryStream,
        MediaFileOption currentFile,
        IReadOnlyList<MediaFileOption> playlist)
    {
        Title = string.IsNullOrWhiteSpace(title) ? currentFile.Name : title;
        IsTemporaryStream = isTemporaryStream;
        IsSavingToDownloads = false;
        _midBufferStallStartTicks = 0;
        IsMidPlaybackBuffering = false;
        CurrentFileIndex = currentFile.FileIndex;

        Playlist.Clear();
        foreach (var item in playlist)
            Playlist.Add(item);
        OnPropertyChanged(nameof(HasMultipleEpisodes));
        OnPropertyChanged(nameof(PlaylistCountLabel));
    }

    public void NotifyTracksUpdated()
    {
        OnPropertyChanged(nameof(HasAudioTracks));
        OnPropertyChanged(nameof(HasSubtitleTracks));
    }

    public void UpdateStreamStats(string speedText, double bufferedPct, double bufferedEndFraction = 0, double inProgressEndFraction = 0)
    {
        StreamStatsText = speedText;
        if (IsBuffering)
        {
            BufferingPercent = (int)Math.Clamp(Math.Round(bufferedPct), 0, 100);
            BufferingLabel = speedText;
        }
        if (bufferedEndFraction > 0)
            BufferedFraction = Math.Clamp(bufferedEndFraction, 0.0, 1.0);
        BufferedProgressFraction = Math.Clamp(Math.Max(inProgressEndFraction, BufferedFraction), 0.0, 1.0);
    }

    /// <summary>
    /// Shows the mid-playback loader only after playback/seeking has remained stalled for at least
    /// <see cref="MidPlaybackBufferDelayMs"/>, preventing flashes on quick local or backward seeks.
    /// </summary>
    public void UpdateMidPlaybackBuffering(
        bool isStalled,
        bool isPausedForCache,
        int cacheBufferingPercent,
        long nowTicksMs)
    {
        if (!isStalled || IsBuffering || IsFilePickerVisible)
        {
            _midBufferStallStartTicks = 0;
            IsMidPlaybackBuffering = false;
            return;
        }

        if (_midBufferStallStartTicks == 0)
            _midBufferStallStartTicks = nowTicksMs;

        if (nowTicksMs - _midBufferStallStartTicks < MidPlaybackBufferDelayMs)
            return;

        BufferingPercent = isPausedForCache ? Math.Clamp(cacheBufferingPercent, 0, 100) : 0;
        IsMidPlaybackBuffering = true;
    }

    public void UpdatePlaybackTime(long currentMs, long totalMs)
    {
        if (totalMs > 0)
        {
            DurationMs = totalMs;
            PositionMs = Math.Clamp(currentMs, 0, totalMs);
            ElapsedText = FormatTime(currentMs);
            DurationText = FormatTime(totalMs);
        }
    }

    public static string FormatTime(long ms)
    {
        if (ms <= 0) return "00:00";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    public void ShowOsd(string message)
    {
        OsdMessage = message;
        IsOsdVisible = true;
    }

    public void HideOsd() => IsOsdVisible = false;

    [RelayCommand]
    private void ToggleRemainingTime()
    {
        ShowRemainingTime = !ShowRemainingTime;
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void TogglePlayPause()
    {
        PlayPauseRequested?.Invoke();
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void SeekBack10() => RequestRelativeSeek(-10_000);

    [RelayCommand]
    private void SeekForward10() => RequestRelativeSeek(10_000);

    [RelayCommand]
    private void ToggleMute()
    {
        IsMuted = !IsMuted;
        VolumeChangedRequested?.Invoke(Volume, IsMuted);
        ShowOsd(IsMuted ? "Muted" : $"Volume: {Volume}%");
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void CyclePlaybackRate()
    {
        var next = PlaybackRate switch
        {
            < 0.9f => 1.0f,
            < 1.2f => 1.25f,
            < 1.4f => 1.5f,
            < 1.9f => 2.0f,
            _ => 0.75f
        };
        SetPlaybackRate(next);
    }

    [RelayCommand]
    private void ToggleFullscreen()
    {
        IsFullscreen = !IsFullscreen;
        FullscreenChangedRequested?.Invoke(IsFullscreen);
        ShowOsd(IsFullscreen ? "Fullscreen" : "Windowed");
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void TogglePlaylistDrawer()
    {
        IsPlaylistDrawerOpen = !IsPlaylistDrawerOpen;
        if (IsPlaylistDrawerOpen) IsShortcutsHelpOpen = false;
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void ToggleShortcutsHelp()
    {
        IsShortcutsHelpOpen = !IsShortcutsHelpOpen;
        if (IsShortcutsHelpOpen) IsPlaylistDrawerOpen = false;
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void ResetBrightness()
    {
        Brightness = 1.0f;
        BrightnessChangedRequested?.Invoke(Brightness);
        ShowOsd("Brightness: 100%");
        WakeHudRequested?.Invoke();
    }

    [RelayCommand]
    private void LoadExternalSubtitle()
    {
        LoadExternalSubtitleRequested?.Invoke();
    }

    [RelayCommand]
    private async Task SelectEpisodeAsync(MediaFileOption? option)
    {
        if (option == null || _onSelectEpisode == null) return;
        IsPlaylistDrawerOpen = false;
        CurrentFileIndex = option.FileIndex;
        ShowConnecting($"{Title} — {option.Name}");
        await _onSelectEpisode(option.FileIndex);
    }

    [RelayCommand]
    private async Task PreviousEpisodeAsync()
    {
        var idx = FindCurrentPlaylistPosition();
        if (idx > 0)
            await SelectEpisodeAsync(Playlist[idx - 1]);
    }

    [RelayCommand]
    private async Task NextEpisodeAsync()
    {
        var idx = FindCurrentPlaylistPosition();
        if (idx >= 0 && idx < Playlist.Count - 1)
            await SelectEpisodeAsync(Playlist[idx + 1]);
    }

    [RelayCommand]
    private async Task SaveToDownloadsAsync()
    {
        if (!CanSaveToDownloads || _onSaveToDownloads == null) return;
        IsSavingToDownloads = true;
        ShowOsd("Saving stream to Downloads…");
        try
        {
            var ok = await _onSaveToDownloads();
            if (ok)
            {
                IsTemporaryStream = false;
                ShowOsd("Saved to Downloads");
            }
            else
            {
                ShowOsd("Already in Downloads");
            }
        }
        catch
        {
            ShowOsd("Could not migrate stream");
        }
        finally
        {
            IsSavingToDownloads = false;
        }
    }

    [RelayCommand]
    private void RequestClose()
    {
        if (IsFullscreen)
        {
            IsFullscreen = false;
            FullscreenChangedRequested?.Invoke(false);
        }
        CloseWindowRequested?.Invoke();
    }

    public void CommitSeek(long targetMs)
    {
        PositionMs = Math.Clamp(targetMs, 0, DurationMs);
        ElapsedText = FormatTime((long)PositionMs);
        SeekAbsoluteRequested?.Invoke((long)PositionMs);
    }

    public void SetVolumeValue(int newVolume)
    {
        Volume = Math.Clamp(newVolume, 0, 150);
        if (Volume > 0 && IsMuted) IsMuted = false;
        VolumeChangedRequested?.Invoke(Volume, IsMuted);
    }

    public void SelectAudioTrackOption(TrackOption? track)
    {
        if (track == null) return;
        SelectedAudioTrack = track;
        AudioTrackSelectedRequested?.Invoke(track.Id);
        ShowOsd($"Audio: {track.Name}");
    }

    public void SelectSubtitleTrackOption(TrackOption? track)
    {
        if (track == null) return;
        SelectedSubtitleTrack = track;
        SubtitleTrackSelectedRequested?.Invoke(track.Id);
        ShowOsd($"Subtitle: {track.Name}");
    }

    /// <summary>
    /// Handles surface clicks while protecting HUD controls from accidental fullscreen toggles (BUG-08).
    /// </summary>
    public void ProcessSurfacePointerPress(bool isOnHudControl, int clickCount)
    {
        WakeHudRequested?.Invoke();
        if (isOnHudControl || IsFilePickerVisible) return;

        if (clickCount >= 2)
            ToggleFullscreen();
        else
            TogglePlayPause();
    }

    /// <summary>
    /// Full VLC keyboard shortcut parity across Windows, macOS, and Linux.
    /// Returns true if the shortcut was handled.
    /// </summary>
    public bool HandleKeyShortcut(string keyName, bool shift, bool ctrl)
    {
        switch (keyName)
        {
            case "Space":
                TogglePlayPause();
                return true;

            case "Left":
                RequestRelativeSeek(ctrl ? -60_000 : shift ? -3_000 : -10_000);
                return true;

            case "Right":
                RequestRelativeSeek(ctrl ? 60_000 : shift ? 3_000 : 10_000);
                return true;

            case "Up":
                if (shift) AdjustBrightness(0.10f);
                else
                {
                    SetVolumeValue(Volume + 5);
                    ShowOsd($"Volume: {Volume}%");
                }
                WakeHudRequested?.Invoke();
                return true;

            case "Down":
                if (shift) AdjustBrightness(-0.10f);
                else
                {
                    SetVolumeValue(Volume - 5);
                    ShowOsd($"Volume: {Volume}%");
                }
                WakeHudRequested?.Invoke();
                return true;

            case "R" when shift:
                Brightness = 1.0f;
                BrightnessChangedRequested?.Invoke(Brightness);
                ShowOsd("Brightness: 100%");
                WakeHudRequested?.Invoke();
                return true;

            case "M":
                ToggleMute();
                return true;

            case "F":
            case "F11":
                ToggleFullscreen();
                return true;

            case "H":
            case "OemQuestion":
                ToggleShortcutsHelp();
                return true;

            case "Escape":
                if (IsShortcutsHelpOpen)
                {
                    IsShortcutsHelpOpen = false;
                    WakeHudRequested?.Invoke();
                }
                else if (IsFullscreen)
                {
                    IsFullscreen = false;
                    FullscreenChangedRequested?.Invoke(false);
                    ShowOsd("Windowed");
                }
                else
                {
                    WakeHudRequested?.Invoke();
                }
                return true;

            case "B":
                CycleAudioTrack();
                return true;

            case "V":
                CycleSubtitleTrack();
                return true;

            case "OemOpenBrackets":
                AdjustRate(-0.25f);
                return true;

            case "OemCloseBrackets":
                AdjustRate(0.25f);
                return true;

            case "OemPlus":
            case "Add":
                SetPlaybackRate(1.0f);
                return true;

            case "S":
                RequestClose();
                return true;

            default:
                return false;
        }
    }

    public async Task ExecuteStopOnceAsync()
    {
        if (Interlocked.Exchange(ref _stopExecuted, 1) != 0)
            return;

        if (_onStopRequested != null)
        {
            try
            {
                await _onStopRequested().ConfigureAwait(false);
            }
            catch
            {
                // Swallow teardown errors so player close never crashes the app
            }
        }
    }

    private void RequestRelativeSeek(long deltaMs)
    {
        SeekRelativeRequested?.Invoke(deltaMs);
        var secs = deltaMs / 1000;
        ShowOsd(secs >= 0 ? $"+{secs}s" : $"{secs}s");
        WakeHudRequested?.Invoke();
    }

    private void AdjustBrightness(float delta)
    {
        Brightness = Math.Clamp(Brightness + delta, 0.50f, 1.80f);
        BrightnessChangedRequested?.Invoke(Brightness);
        ShowOsd($"Brightness: {Math.Round(Brightness * 100)}%");
    }

    private void AdjustRate(float delta) => SetPlaybackRate(PlaybackRate + delta);

    private void SetPlaybackRate(float rate)
    {
        PlaybackRate = Math.Clamp(rate, 0.5f, 2.0f);
        RateChangedRequested?.Invoke(PlaybackRate);
        ShowOsd($"Speed: {PlaybackRate:0.00}x");
        WakeHudRequested?.Invoke();
    }

    private void CycleAudioTrack()
    {
        if (AudioTracks.Count <= 1) return;
        var cur = SelectedAudioTrack != null ? AudioTracks.IndexOf(SelectedAudioTrack) : -1;
        var next = AudioTracks[(cur + 1) % AudioTracks.Count];
        SelectAudioTrackOption(next);
    }

    private void CycleSubtitleTrack()
    {
        if (SubtitleTracks.Count <= 1) return;
        var cur = SelectedSubtitleTrack != null ? SubtitleTracks.IndexOf(SelectedSubtitleTrack) : -1;
        var next = SubtitleTracks[(cur + 1) % SubtitleTracks.Count];
        SelectSubtitleTrackOption(next);
    }

    private int FindCurrentPlaylistPosition()
    {
        for (var i = 0; i < Playlist.Count; i++)
        {
            if (Playlist[i].FileIndex == CurrentFileIndex)
                return i;
        }
        return -1;
    }
}
