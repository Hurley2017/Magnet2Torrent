using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.Desktop.Views;

public partial class PlayerWindow : Window
{
    private readonly AppSettings _settings;
    private readonly TorrentEngineService _engine;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _osdTimer;
    private readonly DispatcherTimer _hudHideTimer;

    private string? _activeStreamUri;
    private IReadOnlyList<string> _pendingCompanionSubtitles = Array.Empty<string>();
    private bool _isDraggingSeek;
    private bool _isDraggingVolume;
    private bool _isPointerOverHud;
    private bool _suppressTrackEvents;
    private bool _tracksInitialized;
    private int _lastTrackCount;
    private bool _eofAnnounced;
    private WindowState _previousWindowState = WindowState.Normal;
    private double _pendingResumeSeconds;
    private long _resumeGuardUntilTicks;
    private bool _resumeSeekDispatched;
    private long _lastProgressEmitTicks;

    public PlayerViewModel ViewModel { get; } = new();

    public PlayerWindow()
    {
        _settings = new AppSettings();
        _engine = null!;
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _osdTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _hudHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        DataContext = ViewModel;
        InitializeComponent();
    }

    public PlayerWindow(AppSettings settings, TorrentEngineService engine)
    {
        _settings = settings;
        _engine = engine;
        DataContext = ViewModel;
        InitializeComponent();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _uiTimer.Tick += (_, _) => PollPlaybackState();

        _osdTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _osdTimer.Tick += (_, _) =>
        {
            _osdTimer.Stop();
            ViewModel.HideOsd();
        };

        _hudHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _hudHideTimer.Tick += (_, _) =>
        {
            _hudHideTimer.Stop();
            if (ViewModel.IsPlaying && !ViewModel.IsBuffering && !ViewModel.IsFilePickerVisible && !ViewModel.IsPlaylistDrawerOpen &&
                !ViewModel.IsShortcutsHelpOpen && !_isPointerOverHud && !AudioTrackBox.IsDropDownOpen && !SubtitleBox.IsDropDownOpen)
            {
                ViewModel.IsHudVisible = false;
                PlayerRoot.Cursor = new Cursor(StandardCursorType.None);
            }
        };

        WireViewModelEvents();

        SeekTrackHost.SizeChanged += (_, _) => UpdateBarVisuals();
        VolumeTrackHost.SizeChanged += (_, _) => UpdateBarVisuals();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.PositionMs) or nameof(PlayerViewModel.DurationMs)
                or nameof(PlayerViewModel.BufferedFraction) or nameof(PlayerViewModel.BufferedProgressFraction)
                or nameof(PlayerViewModel.Volume)
                or nameof(PlayerViewModel.IsMuted))
            {
                UpdateBarVisuals();
            }
        };

        KeyDown += OnWindowKeyDown;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private void WireViewModelEvents()
    {
        ViewModel.PlayPauseRequested += TogglePlayPauseCore;
        ViewModel.SeekRelativeRequested += SeekByMsCore;
        ViewModel.SeekAbsoluteRequested += SeekToMsCore;
        ViewModel.VolumeChangedRequested += (vol, muted) => VideoView.SetVolume(vol, muted);
        ViewModel.RateChangedRequested += rate => VideoView.SetSpeed(rate);
        ViewModel.BrightnessChangedRequested += value => VideoView.SetBrightness(value);
        ViewModel.AudioTrackSelectedRequested += id => VideoView.SetAudioTrack(id);
        ViewModel.SubtitleTrackSelectedRequested += id => VideoView.SetSubtitleTrack(id);
        ViewModel.LoadExternalSubtitleRequested += async () => await LoadExternalSubtitleAsync();
        ViewModel.FullscreenChangedRequested += ApplyFullscreenState;
        ViewModel.CloseWindowRequested += () => Close();
        ViewModel.WakeHudRequested += WakeHud;
    }

    private void UpdateBarVisuals()
    {
        var seekWidth = SeekTrackHost.Bounds.Width;
        if (seekWidth > 0)
        {
            var playFrac = ViewModel.DurationMs > 0 ? Math.Clamp(ViewModel.PositionMs / ViewModel.DurationMs, 0, 1) : 0;
            var bufFrac = Math.Clamp(ViewModel.BufferedFraction, playFrac, 1);

            var playedW = seekWidth * playFrac;
            var bufferedW = seekWidth * bufFrac;
            var progFrac = Math.Clamp(ViewModel.BufferedProgressFraction, bufFrac, 1);
            var progW = seekWidth * progFrac;
            var thumbLeft = Math.Clamp(playedW - 7, 0, Math.Max(0, seekWidth - 14));

            if (double.IsNaN(SeekPlayedFill.Width) || Math.Abs(SeekPlayedFill.Width - playedW) > 0.25)
                SeekPlayedFill.Width = playedW;
            if (double.IsNaN(SeekBufferedFill.Width) || Math.Abs(SeekBufferedFill.Width - bufferedW) > 0.25)
                SeekBufferedFill.Width = bufferedW;
            if (double.IsNaN(SeekProgressFill.Width) || Math.Abs(SeekProgressFill.Width - progW) > 0.25)
                SeekProgressFill.Width = progW;
            if (Math.Abs(SeekThumb.Margin.Left - thumbLeft) > 0.25)
                SeekThumb.Margin = new Thickness(thumbLeft, 0, 0, 0);
        }

        var volWidth = VolumeTrackHost.Bounds.Width;
        if (volWidth > 0)
        {
            var volFrac = ViewModel.IsMuted ? 0.0 : Math.Clamp(ViewModel.Volume / 150.0, 0, 1);
            var volFillW = volWidth * volFrac;
            var vThumbLeft = Math.Clamp(volFillW - 6, 0, Math.Max(0, volWidth - 12));
            if (double.IsNaN(VolumeFill.Width) || Math.Abs(VolumeFill.Width - volFillW) > 0.25)
                VolumeFill.Width = volFillW;
            if (Math.Abs(VolumeThumb.Margin.Left - vThumbLeft) > 0.25)
                VolumeThumb.Margin = new Thickness(vThumbLeft, 0, 0, 0);
        }
    }

    private void EnsurePlayerInitialized()
    {
        if (VideoView.IsMpvInitialized) return;

        VideoView.EnsureInitialized(
            _settings.HardwareDecoding,
            _settings.PreferredAudioLang,
            _settings.PreferredSubtitleLang);

        VideoView.SetVolume(ViewModel.Volume, ViewModel.IsMuted);
        VideoView.SetSpeed(ViewModel.PlaybackRate);
        VideoView.SetBrightness(ViewModel.Brightness);
    }

    public void ShowConnecting(
        string title,
        Func<Task> onStopRequested,
        StreamPlaybackContext? playbackContext = null)
    {
        _activeStreamUri = null;
        _tracksInitialized = false;
        _lastTrackCount = 0;
        _eofAnnounced = false;
        _pendingResumeSeconds = playbackContext?.ResumeAtSeconds >= 3.0 ? playbackContext.ResumeAtSeconds : 0;
        _resumeGuardUntilTicks = 0;
        _resumeSeekDispatched = false;
        _lastProgressEmitTicks = 0;

        ViewModel.ConfigureCallbacks(
            onStopRequested,
            playbackContext: playbackContext);
        ViewModel.ShowConnecting(title);
        StopPlaybackOnly();
    }

    public void PlayStream(
        ActiveStreamHandle handle,
        Func<Task> onStopRequested,
        Func<int, Task> onSelectEpisode,
        Func<Task<bool>> onSaveToDownloads,
        StreamPlaybackContext? playbackContext = null,
        Action<double, double>? onPlaybackProgress = null)
    {
        ViewModel.ConfigureCallbacks(
            onStopRequested,
            onSelectEpisode,
            onSaveToDownloads,
            playbackContext,
            onPlaybackProgress);
        ViewModel.LoadStreamMetadata(handle.Title, handle.IsTemporaryStream, handle.CurrentFile, handle.Playlist);
        _activeStreamUri = handle.StreamUri;
        _pendingCompanionSubtitles = handle.SubtitleUris;
        _tracksInitialized = false;
        _lastTrackCount = 0;
        _eofAnnounced = false;
        _lastProgressEmitTicks = 0;
        _resumeSeekDispatched = false;

        var resumeSec = playbackContext?.ResumeAtSeconds ?? 0;
        _pendingResumeSeconds = resumeSec >= 3.0 ? resumeSec : 0;
        _resumeGuardUntilTicks = _pendingResumeSeconds > 0 ? Environment.TickCount64 + 12_000 : 0;

        try
        {
            EnsurePlayerInitialized();
            ViewModel.IsPlaying = true;
            ViewModel.IsBuffering = true;
            ViewModel.IsMidPlaybackBuffering = false;
            ViewModel.BufferingLabel = _pendingResumeSeconds > 0
                ? $"Opening stream (resuming at {WatchHistoryEntry.FormatDurationSeconds(_pendingResumeSeconds)})…"
                : "Opening video stream…";
            VideoView.LoadMedia(handle.StreamUri, _pendingResumeSeconds);
            _uiTimer.Start();
            WakeHud();
        }
        catch (Exception ex)
        {
            ViewModel.IsBuffering = true;
            ViewModel.BufferingLabel = $"Could not initialize libmpv engine: {ex.Message}";
            ViewModel.ShowOsd("Video engine error");
        }
    }

    public void UpdateStreamStats(StreamStatsSnapshot stats)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var playFrac = ViewModel.DurationMs > 0 ? ViewModel.PositionMs / ViewModel.DurationMs : 0;
            var ranges = _engine.GetStreamBufferRanges(_activeStreamUri, playFrac);
            ViewModel.UpdateStreamStats(stats.SpeedText, stats.BufferedPct,
                Math.Max(ViewModel.BufferedFraction, ranges.VerifiedEnd), ranges.InProgressEnd);
        });
    }

    public void TriggerPlayPause() => TogglePlayPauseCore();
    public void TriggerSeekRelative(long deltaMs) => SeekByMsCore(deltaMs);
    public void TriggerToggleFullscreen() => ViewModel.ToggleFullscreenCommand.Execute(null);

    public async Task CloseAndWaitAsync()
    {
        StopPlaybackOnly();
        await ViewModel.ExecuteStopOnceAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (IsVisible) Close();
        });
    }

    private void TogglePlayPauseCore()
    {
        if (!VideoView.IsMpvInitialized) return;

        if (ViewModel.IsPlaying)
        {
            VideoView.SetPaused(true);
            ViewModel.IsPlaying = false;
            ViewModel.IsHudVisible = true;
            _hudHideTimer.Stop();
            ShowOsdTimed("Paused");
        }
        else
        {
            if (_eofAnnounced && ViewModel.DurationMs > 0)
            {
                VideoView.SeekAbsoluteSeconds(0);
                _eofAnnounced = false;
            }
            VideoView.SetPaused(false);
            ViewModel.IsPlaying = true;
            ShowOsdTimed("Playing");
            WakeHud();
        }
    }

    private void SeekByMsCore(long deltaMs)
    {
        if (!VideoView.IsMpvInitialized || ViewModel.DurationMs <= 0) return;
        var next = (long)Math.Clamp(ViewModel.PositionMs + deltaMs, 0, Math.Max(0, ViewModel.DurationMs - 500));
        SeekToMsCore(next, suppressOsd: true);
        var secs = deltaMs / 1000;
        ShowOsdTimed(secs >= 0 ? $"+{secs}s ({ViewModel.ElapsedText})" : $"{secs}s ({ViewModel.ElapsedText})");
    }

    private void SeekToMsCore(long targetMs) => SeekToMsCore(targetMs, suppressOsd: false);

    private void SeekToMsCore(long targetMs, bool suppressOsd)
    {
        if (!VideoView.IsMpvInitialized || ViewModel.DurationMs <= 0) return;
        var clamped = (long)Math.Clamp(targetMs, 0, Math.Max(0, ViewModel.DurationMs - 200));
        VideoView.SeekAbsoluteSeconds(clamped / 1000.0);
        _eofAnnounced = false;
        ViewModel.UpdatePlaybackTime(clamped, (long)ViewModel.DurationMs);
        if (!suppressOsd)
            ShowOsdTimed($"Seek {ViewModel.ElapsedText}");
    }

    private void ApplyFullscreenState(bool fullscreen)
    {
        if (fullscreen)
        {
            _previousWindowState = WindowState;
            WindowState = WindowState.FullScreen;
        }
        else
        {
            WindowState = _previousWindowState == WindowState.FullScreen ? WindowState.Normal : _previousWindowState;
            ViewModel.IsHudVisible = true;
        }
    }

    private void RefreshTracks(bool applyPreferredLanguages)
    {
        if (!VideoView.IsMpvInitialized) return;
        _suppressTrackEvents = true;
        try
        {
            var (audioTracks, activeAid, subtitleTracks, activeSid) = VideoView.GetTracks();

            ViewModel.AudioTracks.Clear();
            foreach (var t in audioTracks)
                ViewModel.AudioTracks.Add(t);

            if (applyPreferredLanguages && !string.IsNullOrWhiteSpace(_settings.PreferredAudioLang))
            {
                var pref = ViewModel.AudioTracks.FirstOrDefault(t =>
                    t.Id > 0 && t.Name.Contains(_settings.PreferredAudioLang, StringComparison.OrdinalIgnoreCase));
                if (pref != null)
                {
                    VideoView.SetAudioTrack(pref.Id);
                    activeAid = pref.Id;
                }
            }

            ViewModel.SelectedAudioTrack = ViewModel.AudioTracks.FirstOrDefault(t => t.Id == activeAid)
                ?? ViewModel.AudioTracks.FirstOrDefault();

            ViewModel.SubtitleTracks.Clear();
            foreach (var t in subtitleTracks)
                ViewModel.SubtitleTracks.Add(t);

            if (applyPreferredLanguages && !string.IsNullOrWhiteSpace(_settings.PreferredSubtitleLang))
            {
                var prefSub = ViewModel.SubtitleTracks.FirstOrDefault(t =>
                    t.Id > 0 && t.Name.Contains(_settings.PreferredSubtitleLang, StringComparison.OrdinalIgnoreCase));
                if (prefSub != null)
                {
                    VideoView.SetSubtitleTrack(prefSub.Id);
                    activeSid = prefSub.Id;
                }
            }

            ViewModel.SelectedSubtitleTrack = ViewModel.SubtitleTracks.FirstOrDefault(t => t.Id == activeSid)
                ?? ViewModel.SubtitleTracks.FirstOrDefault();
            ViewModel.NotifyTracksUpdated();
        }
        finally
        {
            _suppressTrackEvents = false;
        }
    }

    private async Task LoadExternalSubtitleAsync()
    {
        if (!VideoView.IsMpvInitialized) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Subtitle File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Subtitle Files") { Patterns = ["*.srt", "*.ass", "*.ssa", "*.vtt", "*.sub"] },
                FilePickerFileTypes.All
            ]
        });

        var file = files.FirstOrDefault();
        var localPath = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath)) return;

        VideoView.AddExternalSubtitle(localPath, select: true);
        await Task.Delay(250);
        Dispatcher.UIThread.Post(() => RefreshTracks(applyPreferredLanguages: false));
        ShowOsdTimed($"Loaded: {Path.GetFileName(localPath)}");
    }

    private void PollPlaybackState()
    {
        if (!VideoView.IsMpvInitialized) return;

        var snap = VideoView.PollStateAndDrainEvents(out var fileLoaded, out var endFile);

        if ((fileLoaded || snap.TrackCount > 0 || snap.DurationSec > 0) && !_tracksInitialized)
        {
            _tracksInitialized = true;
            _lastTrackCount = snap.TrackCount;
            ViewModel.IsBuffering = false;
            VideoView.SetBrightness(ViewModel.Brightness);
            VideoView.SetSpeed(ViewModel.PlaybackRate);
            VideoView.SetVolume(ViewModel.Volume, ViewModel.IsMuted);
            if (_pendingCompanionSubtitles.Count > 0)
            {
                foreach (var sub in _pendingCompanionSubtitles)
                {
                    if (!string.IsNullOrWhiteSpace(sub))
                        VideoView.AddExternalSubtitle(sub, select: false);
                }
                _pendingCompanionSubtitles = Array.Empty<string>();
            }
            RefreshTracks(applyPreferredLanguages: true);

            if (_pendingResumeSeconds >= 3.0 &&
                snap.DurationSec > 1 &&
                _pendingResumeSeconds < snap.DurationSec - 2 &&
                snap.PositionSec < Math.Max(0, _pendingResumeSeconds - 6) &&
                !_resumeSeekDispatched)
            {
                _resumeSeekDispatched = true;
                VideoView.SeekAbsoluteSeconds(_pendingResumeSeconds);
                ShowOsdTimed($"Resuming at {WatchHistoryEntry.FormatDurationSeconds(_pendingResumeSeconds)}");
            }

            WakeHud();
        }
        else if (_tracksInitialized && snap.TrackCount > 0 && snap.TrackCount != _lastTrackCount)
        {
            _lastTrackCount = snap.TrackCount;
            RefreshTracks(applyPreferredLanguages: false);
        }

        if (_pendingResumeSeconds >= 3.0)
        {
            if (snap.DurationSec > 1 && Math.Abs(snap.PositionSec - _pendingResumeSeconds) <= 8)
            {
                _pendingResumeSeconds = 0;
                _resumeGuardUntilTicks = 0;
            }
            else if (_tracksInitialized && Environment.TickCount64 >= _resumeGuardUntilTicks)
            {
                _pendingResumeSeconds = 0;
                _resumeGuardUntilTicks = 0;
            }
        }

        if (endFile && !_tracksInitialized && snap.DurationSec <= 0)
        {
            var err = VideoView.LastEndFileError;
            ViewModel.IsPlaying = false;
            ViewModel.IsMidPlaybackBuffering = false;
            ViewModel.IsBuffering = true;
            ViewModel.BufferingLabel = !string.IsNullOrWhiteSpace(err)
                ? $"Stream playback error: {err}"
                : "Stream ended before video metadata could be loaded.";
            ShowOsdTimed("Stream failed to load");
            return;
        }

        var nowTicks = Environment.TickCount64;
        var isStalled = _tracksInitialized && !snap.IsEofReached &&
                        (snap.IsPausedForCache || snap.IsSeeking || (snap.IsCoreIdle && !snap.IsPaused));
        ViewModel.UpdateMidPlaybackBuffering(
            isStalled,
            snap.IsPausedForCache,
            snap.CacheBufferingPercent,
            nowTicks);

        if (!_isDraggingSeek && snap.DurationSec > 0)
        {
            var curMs = (long)Math.Round(snap.PositionSec * 1000.0);
            var lenMs = (long)Math.Round(snap.DurationSec * 1000.0);
            ViewModel.UpdatePlaybackTime(curMs, lenMs);

            var playFrac = Math.Clamp(snap.PositionSec / snap.DurationSec, 0.0, 1.0);
            var ranges = _engine.GetStreamBufferRanges(_activeStreamUri, playFrac);
            var mpvCacheFrac = Math.Clamp(snap.CacheEndSec / snap.DurationSec, 0.0, 1.0);
            var verifiedFrac = Math.Max(ranges.VerifiedEnd, mpvCacheFrac);
            ViewModel.BufferedFraction = verifiedFrac;
            ViewModel.BufferedProgressFraction = Math.Max(ranges.InProgressEnd, verifiedFrac);

            if (_tracksInitialized && _pendingResumeSeconds <= 0 && nowTicks - _lastProgressEmitTicks >= 5_000)
            {
                _lastProgressEmitTicks = nowTicks;
                ViewModel.ReportPlaybackProgress(snap.PositionSec, snap.DurationSec);
            }
        }

        if ((endFile || snap.IsEofReached) && !_eofAnnounced && snap.DurationSec > 0)
        {
            _eofAnnounced = true;
            ViewModel.IsPlaying = false;
            ViewModel.IsHudVisible = true;
            _hudHideTimer.Stop();
            if (_tracksInitialized && _pendingResumeSeconds <= 0)
            {
                _lastProgressEmitTicks = nowTicks;
                ViewModel.ReportPlaybackProgress(snap.DurationSec, snap.DurationSec);
            }
            ShowOsdTimed("Playback finished");
        }
        else if (!snap.IsEofReached)
        {
            var shouldBePlaying = !snap.IsPaused;
            if (ViewModel.IsPlaying != shouldBePlaying)
            {
                ViewModel.IsPlaying = shouldBePlaying;
                if (!shouldBePlaying)
                {
                    ViewModel.IsHudVisible = true;
                    _hudHideTimer.Stop();
                    if (_tracksInitialized && snap.DurationSec > 1 && _pendingResumeSeconds <= 0)
                    {
                        _lastProgressEmitTicks = nowTicks;
                        ViewModel.ReportPlaybackProgress(snap.PositionSec, snap.DurationSec);
                    }
                }
            }
        }
    }

    private void ShowOsdTimed(string message)
    {
        ViewModel.ShowOsd(message);
        RestartOsdTimer();
    }

    private void RestartOsdTimer()
    {
        _osdTimer.Stop();
        _osdTimer.Start();
    }

    private void WakeHud()
    {
        PlayerRoot.Cursor = Cursor.Default;
        ViewModel.IsHudVisible = true;
        _hudHideTimer.Stop();
        if (ViewModel.IsPlaying && !_isPointerOverHud)
            _hudHideTimer.Start();
    }

    private void PlayerRoot_OnPointerMoved(object? sender, PointerEventArgs e) => WakeHud();

    private void HudBar_OnPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerOverHud = true;
        _hudHideTimer.Stop();
    }

    private void HudBar_OnPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerOverHud = false;
        WakeHud();
    }

    private void VideoHitSurface_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            ViewModel.ProcessSurfacePointerPress(isOnHudControl: false, e.ClickCount);
    }

    // ─── Click & Drag Seek Track ─────────────────────────────────────────────

    private void SeekTrackHost_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SeekTrackHost).Properties.IsLeftButtonPressed) return;
        _isDraggingSeek = true;
        e.Pointer.Capture(SeekTrackHost);
        ApplySeekPointerX(e.GetPosition(SeekTrackHost).X, commitToPlayer: true);
        e.Handled = true;
    }

    private void SeekTrackHost_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var posX = e.GetPosition(SeekTrackHost).X;
        UpdateSeekHoverPreview(posX);
        if (!_isDraggingSeek) return;
        ApplySeekPointerX(posX, commitToPlayer: false);
        e.Handled = true;
    }

    private void SeekTrackHost_OnPointerExited(object? sender, PointerEventArgs e)
    {
        ViewModel.IsSeekHoverVisible = false;
    }

    private void UpdateSeekHoverPreview(double x)
    {
        var width = SeekTrackHost.Bounds.Width;
        if (width <= 0 || ViewModel.DurationMs <= 0)
        {
            ViewModel.IsSeekHoverVisible = false;
            return;
        }
        var frac = Math.Clamp(x / width, 0.0, 1.0);
        var hoverMs = (long)Math.Round(frac * ViewModel.DurationMs);
        ViewModel.SeekHoverText = PlayerViewModel.FormatTime(hoverMs);
        ViewModel.IsSeekHoverVisible = true;
        var pillLeft = Math.Clamp(x - 24, 0, Math.Max(0, width - 56));
        SeekHoverPill.Margin = new Thickness(pillLeft, 0, 0, 0);
    }

    private void SeekTrackHost_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingSeek) return;
        _isDraggingSeek = false;
        e.Pointer.Capture(null);
        ApplySeekPointerX(e.GetPosition(SeekTrackHost).X, commitToPlayer: true);
        e.Handled = true;
    }

    private void ApplySeekPointerX(double x, bool commitToPlayer)
    {
        var width = SeekTrackHost.Bounds.Width;
        if (width <= 0 || ViewModel.DurationMs <= 0) return;
        var frac = Math.Clamp(x / width, 0.0, 1.0);
        var targetMs = (long)Math.Round(frac * ViewModel.DurationMs);
        ViewModel.PositionMs = targetMs;
        ViewModel.ElapsedText = PlayerViewModel.FormatTime(targetMs);
        UpdateBarVisuals();
        if (commitToPlayer)
            ViewModel.CommitSeek(targetMs);
    }

    // ─── Click & Drag Volume Bar ─────────────────────────────────────────────

    private void VolumeTrackHost_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(VolumeTrackHost).Properties.IsLeftButtonPressed) return;
        _isDraggingVolume = true;
        e.Pointer.Capture(VolumeTrackHost);
        ApplyVolumePointerX(e.GetPosition(VolumeTrackHost).X);
        e.Handled = true;
    }

    private void VolumeTrackHost_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingVolume) return;
        ApplyVolumePointerX(e.GetPosition(VolumeTrackHost).X);
        e.Handled = true;
    }

    private void VolumeTrackHost_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingVolume) return;
        _isDraggingVolume = false;
        e.Pointer.Capture(null);
        ApplyVolumePointerX(e.GetPosition(VolumeTrackHost).X);
        e.Handled = true;
    }

    private void ApplyVolumePointerX(double x)
    {
        var width = VolumeTrackHost.Bounds.Width;
        if (width <= 0) return;
        var frac = Math.Clamp(x / width, 0.0, 1.0);
        var vol = (int)Math.Round(frac * 150.0);
        ViewModel.SetVolumeValue(vol);
        UpdateBarVisuals();
    }

    private void AudioTrackBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressTrackEvents) return;
        if (AudioTrackBox.SelectedItem is TrackOption opt)
        {
            ViewModel.SelectAudioTrackOption(opt);
            RestartOsdTimer();
        }
    }

    private void SubtitleBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressTrackEvents) return;
        if (SubtitleBox.SelectedItem is TrackOption opt)
        {
            ViewModel.SelectSubtitleTrackOption(opt);
            RestartOsdTimer();
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (ViewModel.IsFilePickerVisible)
        {
            if (e.Key == Key.Escape)
            {
                ViewModel.CancelFilePickerCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (AudioTrackBox.IsDropDownOpen || SubtitleBox.IsDropDownOpen) return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);

        if (ViewModel.HandleKeyShortcut(e.Key.ToString(), shift, ctrl))
        {
            e.Handled = true;
            if (ViewModel.IsOsdVisible)
                RestartOsdTimer();
        }
    }

    private void StopPlaybackOnly()
    {
        _uiTimer.Stop();
        ViewModel.UpdateMidPlaybackBuffering(false, false, 0, 0);
        try
        {
            VideoView.StopPlayback();
        }
        catch { }
    }

    private void EmitCurrentProgressSnapshot()
    {
        if (_tracksInitialized && ViewModel.DurationMs > 1000 && _pendingResumeSeconds <= 0)
        {
            ViewModel.ReportPlaybackProgress(ViewModel.PositionMs / 1000.0, ViewModel.DurationMs / 1000.0);
        }
        else if (_pendingResumeSeconds >= 3.0)
        {
            ViewModel.ReportPlaybackProgress(_pendingResumeSeconds, ViewModel.DurationMs > 1000 ? ViewModel.DurationMs / 1000.0 : 0);
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        EmitCurrentProgressSnapshot();
        _uiTimer.Stop();
        _osdTimer.Stop();
        _hudHideTimer.Stop();
        ViewModel.CancelActiveFilePicker();
        VideoView.RequestShutdown();
        _ = Task.Run(async () => await ViewModel.ExecuteStopOnceAsync());
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        try
        {
            VideoView.Dispose();
        }
        catch { }
    }
}
