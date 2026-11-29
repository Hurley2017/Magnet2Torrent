using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using Magnet2Torrent.Models;
using Microsoft.Win32;

namespace Magnet2Torrent.Controls;

public sealed class TrackItem
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
}

public partial class BuiltInPlayerControl : UserControl, IDisposable
{
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _hideHudTimer;
    private LibVLC? _libVlc;
    private MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;

    private bool _isDraggingSeek;
    private bool _suppressTrackEvents;
    private bool _isFullscreen;
    private int _desiredVolume = 100;
    private bool _desiredMute;
    private float _desiredBrightness = 1.0f;
    private float _desiredRate = 1.0f;
    private IReadOnlyList<string> _pendingSubUris = [];

    private IReadOnlyList<MediaFileOption> _playlist = [];
    private int _currentTrackPos = -1;

    public event Action? CloseRequested;
    public event Action<bool>? FullscreenChanged;
    public event Action<MediaFileOption>? TrackSwitchRequested;

    public BuiltInPlayerControl()
    {
        InitializeComponent();

        SpeedBox.ItemsSource = new[] { "0.75x", "1.0x", "1.25x", "1.5x", "2.0x" };
        SpeedBox.SelectedIndex = 1;

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _uiTimer.Tick += UiTimer_Tick;

        _hideHudTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3.5)
        };
        _hideHudTimer.Tick += (_, _) =>
        {
            _hideHudTimer.Stop();
            if (_mediaPlayer?.IsPlaying == true)
            {
                TopHud.Visibility = Visibility.Collapsed;
                BottomHud.Visibility = Visibility.Collapsed;
            }
        };

        Loaded += BuiltInPlayerControl_Loaded;
    }

    private void BuiltInPlayerControl_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureVlcInitialized();
    }

    private void EnsureVlcInitialized()
    {
        if (_libVlc != null && _mediaPlayer != null) return;

        Core.Initialize();
        _libVlc = new LibVLC("--no-video-title-show", "--network-caching=2000");
        _mediaPlayer = new MediaPlayer(_libVlc);

        _mediaPlayer.Playing += (_, _) => Dispatcher.BeginInvoke(OnMediaPlaying);
        _mediaPlayer.Paused += (_, _) => Dispatcher.BeginInvoke(() => PlayPauseBtn.Content = "Play");
        _mediaPlayer.Stopped += (_, _) => Dispatcher.BeginInvoke(() => PlayPauseBtn.Content = "Play");
        _mediaPlayer.EndReached += (_, _) => Dispatcher.BeginInvoke(OnMediaEnded);
        _mediaPlayer.Buffering += (_, args) => Dispatcher.BeginInvoke(() =>
        {
            if (args.Cache < 99.5f)
            {
                ShowStatus($"Buffering… {args.Cache:0}%");
            }
            else
            {
                HideStatus();
            }
        });
        _mediaPlayer.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            ShowStatus("Playback error — torrent may have no active peers or unsupported media.");
        });
        _mediaPlayer.ESAdded += (_, _) => Dispatcher.BeginInvoke(RefreshTracks);

        VlcVideoView.MediaPlayer = _mediaPlayer;
    }

    public void ShowConnecting(string title)
    {
        EnsureVlcInitialized();
        TitleText.Text = title;
        StreamStatsText.Text = "Connecting to swarm…";
        TrackBadgeText.Visibility = Visibility.Collapsed;
        PrevTrackBtn.Visibility = Visibility.Collapsed;
        NextTrackBtn.Visibility = Visibility.Collapsed;
        ShowStatus("Connecting to P2P swarm & loading metadata…");
        WakeHud();
    }

    public void UpdateStreamStats(string statsText)
    {
        StreamStatsText.Text = statsText;
    }

    public void PlayStream(
        string displayTitle,
        string mediaUri,
        MediaFileOption currentFile,
        IReadOnlyList<MediaFileOption> playlist,
        IReadOnlyList<string> subtitleUris)
    {
        EnsureVlcInitialized();
        if (_libVlc == null || _mediaPlayer == null) return;

        StopPlaybackOnly();

        _playlist = playlist;
        _currentTrackPos = -1;
        for (var i = 0; i < playlist.Count; i++)
        {
            if (playlist[i].FileIndex == currentFile.FileIndex)
            {
                _currentTrackPos = i;
                break;
            }
        }

        TitleText.Text = $"{displayTitle}  —  {currentFile.Name}";
        if (playlist.Count > 1 && _currentTrackPos >= 0)
        {
            TrackBadgeText.Text = $"TRACK {_currentTrackPos + 1} / {playlist.Count}";
            TrackBadgeText.Visibility = Visibility.Visible;
            PrevTrackBtn.Visibility = Visibility.Visible;
            NextTrackBtn.Visibility = Visibility.Visible;
            PrevTrackBtn.IsEnabled = _currentTrackPos > 0;
            NextTrackBtn.IsEnabled = _currentTrackPos < playlist.Count - 1;
        }
        else
        {
            TrackBadgeText.Visibility = Visibility.Collapsed;
            PrevTrackBtn.Visibility = Visibility.Collapsed;
            NextTrackBtn.Visibility = Visibility.Collapsed;
        }

        _pendingSubUris = subtitleUris;
        ShowStatus("Buffering stream…");

        var uri = new Uri(mediaUri);
        _currentMedia = new Media(_libVlc, uri);
        foreach (var sub in subtitleUris)
        {
            if (Uri.TryCreate(sub, UriKind.Absolute, out var subUri))
                _currentMedia.AddSlave(MediaSlaveType.Subtitle, 4, subUri);
        }

        _mediaPlayer.Play(_currentMedia);
        _uiTimer.Start();
        WakeHud();
        Focus();
    }

    public void StopPlaybackOnly()
    {
        _uiTimer.Stop();
        _hideHudTimer.Stop();
        try { _mediaPlayer?.Stop(); } catch { }
        try { _currentMedia?.Dispose(); } catch { }
        _currentMedia = null;
        SeekSlider.Value = 0;
        ElapsedText.Text = "00:00";
        DurationText.Text = "00:00";
        AudioTrackBox.ItemsSource = null;
        SubtitleBox.ItemsSource = null;
        HideStatus();
    }

    private void OnMediaPlaying()
    {
        if (_mediaPlayer == null) return;
        HideStatus();
        PlayPauseBtn.Content = "Pause";

        _mediaPlayer.Mute = _desiredMute;
        _mediaPlayer.Volume = _desiredVolume;
        ApplyBrightness();
        _mediaPlayer.SetRate(_desiredRate);
        RefreshTracks();
    }

    private void OnMediaEnded()
    {
        PlayPauseBtn.Content = "Play";
        WakeHud();
        if (_playlist.Count > 1 && _currentTrackPos >= 0 && _currentTrackPos < _playlist.Count - 1)
        {
            TrackSwitchRequested?.Invoke(_playlist[_currentTrackPos + 1]);
        }
    }

    private void RefreshTracks()
    {
        if (_mediaPlayer == null) return;
        _suppressTrackEvents = true;
        try
        {
            var audioDescs = _mediaPlayer.AudioTrackDescription ?? Array.Empty<TrackDescription>();
            var audioItems = audioDescs.Select(t => new TrackItem
            {
                Id = t.Id,
                Name = string.IsNullOrWhiteSpace(t.Name) ? $"Track {t.Id}" : t.Name
            }).ToList();
            AudioTrackBox.ItemsSource = audioItems;
            var curAudio = _mediaPlayer.AudioTrack;
            AudioTrackBox.SelectedItem = audioItems.FirstOrDefault(a => a.Id == curAudio) ?? audioItems.FirstOrDefault();

            var spuDescs = _mediaPlayer.SpuDescription ?? Array.Empty<TrackDescription>();
            var subItems = spuDescs.Select(s => new TrackItem
            {
                Id = s.Id,
                Name = string.IsNullOrWhiteSpace(s.Name) ? $"Subtitle {s.Id}" : s.Name
            }).ToList();
            SubtitleBox.ItemsSource = subItems;
            var curSpu = _mediaPlayer.Spu;
            SubtitleBox.SelectedItem = subItems.FirstOrDefault(s => s.Id == curSpu) ?? subItems.FirstOrDefault();
        }
        finally
        {
            _suppressTrackEvents = false;
        }
    }

    private void ApplyBrightness()
    {
        if (_mediaPlayer == null) return;
        try
        {
            if (Math.Abs(_desiredBrightness - 1.0f) < 0.02f)
            {
                _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Brightness, 1.0f);
                _mediaPlayer.SetAdjustInt(VideoAdjustOption.Enable, 0);
            }
            else
            {
                _mediaPlayer.SetAdjustInt(VideoAdjustOption.Enable, 1);
                _mediaPlayer.SetAdjustFloat(VideoAdjustOption.Brightness, _desiredBrightness);
            }
        }
        catch
        {
            // Ignore when media surface not yet created
        }
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        if (_mediaPlayer == null || _isDraggingSeek) return;
        var len = _mediaPlayer.Length;
        var cur = _mediaPlayer.Time;
        if (len > 0)
        {
            SeekSlider.Maximum = len;
            SeekSlider.Value = Math.Clamp(cur, 0, len);
            ElapsedText.Text = FormatTime(cur);
            DurationText.Text = FormatTime(len);
        }
    }

    private static string FormatTime(long ms)
    {
        if (ms <= 0) return "00:00";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    private void ShowStatus(string text)
    {
        StatusBannerText.Text = text;
        StatusBanner.Visibility = Visibility.Visible;
    }

    private void HideStatus()
    {
        StatusBanner.Visibility = Visibility.Collapsed;
    }

    private void WakeHud()
    {
        TopHud.Visibility = Visibility.Visible;
        BottomHud.Visibility = Visibility.Visible;
        _hideHudTimer.Stop();
        if (_mediaPlayer?.IsPlaying == true)
            _hideHudTimer.Start();
    }

    private void OverlayRoot_MouseMove(object sender, MouseEventArgs e) => WakeHud();

    private void OverlayRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        WakeHud();
        if (e.ClickCount == 2)
        {
            ToggleFullscreen();
        }
        else if (e.OriginalSource == OverlayRoot)
        {
            TogglePlayPause();
        }
    }

    private void TogglePlayPause()
    {
        if (_mediaPlayer == null) return;
        if (_mediaPlayer.IsPlaying)
            _mediaPlayer.Pause();
        else
            _mediaPlayer.Play();
        WakeHud();
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        FullscreenBtn.Content = _isFullscreen ? "Exit Full" : "Fullscreen";
        FullscreenChanged?.Invoke(_isFullscreen);
        WakeHud();
    }

    public void ExitFullscreenIfNeeded()
    {
        if (!_isFullscreen) return;
        _isFullscreen = false;
        FullscreenBtn.Content = "Fullscreen";
        FullscreenChanged?.Invoke(false);
    }

    private void SeekByMs(long deltaMs)
    {
        if (_mediaPlayer == null || _mediaPlayer.Length <= 0) return;
        var next = Math.Clamp(_mediaPlayer.Time + deltaMs, 0, Math.Max(0, _mediaPlayer.Length - 500));
        _mediaPlayer.Time = next;
        SeekSlider.Value = next;
        ElapsedText.Text = FormatTime(next);
        WakeHud();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        ExitFullscreenIfNeeded();
        CloseRequested?.Invoke();
    }

    private void StopBtn_Click(object sender, RoutedEventArgs e)
    {
        ExitFullscreenIfNeeded();
        CloseRequested?.Invoke();
    }

    private void FullscreenBtn_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void PlayPauseBtn_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
    private void SkipBackBtn_Click(object sender, RoutedEventArgs e) => SeekByMs(-10_000);
    private void SkipForward10Btn_Click(object sender, RoutedEventArgs e) => SeekByMs(10_000);
    private void SkipForward30Btn_Click(object sender, RoutedEventArgs e) => SeekByMs(30_000);

    private void PrevTrackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTrackPos > 0)
            TrackSwitchRequested?.Invoke(_playlist[_currentTrackPos - 1]);
    }

    private void NextTrackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTrackPos >= 0 && _currentTrackPos < _playlist.Count - 1)
            TrackSwitchRequested?.Invoke(_playlist[_currentTrackPos + 1]);
    }

    private void SeekSlider_DragStart(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void SeekSlider_DragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        if (_mediaPlayer != null && _mediaPlayer.Length > 0)
        {
            _mediaPlayer.Time = (long)SeekSlider.Value;
        }
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek && _mediaPlayer != null && _mediaPlayer.Length > 0)
        {
            ElapsedText.Text = FormatTime((long)e.NewValue);
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _desiredVolume = (int)Math.Round(e.NewValue);
        if (_desiredVolume > 0 && _desiredMute)
            _desiredMute = false;

        if (_mediaPlayer != null)
        {
            _mediaPlayer.Mute = _desiredMute;
            _mediaPlayer.Volume = _desiredVolume;
        }
        if (MuteBtn != null)
            MuteBtn.Content = _desiredMute ? "MUTED" : $"VOL {_desiredVolume}%";
    }

    private void MuteBtn_Click(object sender, RoutedEventArgs e)
    {
        _desiredMute = !_desiredMute;
        if (_mediaPlayer != null) _mediaPlayer.Mute = _desiredMute;
        MuteBtn.Content = _desiredMute ? "MUTED" : $"VOL {_desiredVolume}%";
        WakeHud();
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _desiredBrightness = (float)e.NewValue;
        if (BrightnessResetBtn != null)
            BrightnessResetBtn.Content = $"BRI {_desiredBrightness:0.0}";
        ApplyBrightness();
    }

    private void BrightnessResetBtn_Click(object sender, RoutedEventArgs e)
    {
        BrightnessSlider.Value = 1.0;
        WakeHud();
    }

    private void AudioTrackBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTrackEvents || _mediaPlayer == null) return;
        if (AudioTrackBox.SelectedItem is TrackItem item)
            _mediaPlayer.SetAudioTrack(item.Id);
    }

    private void SubtitleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTrackEvents || _mediaPlayer == null) return;
        if (SubtitleBox.SelectedItem is TrackItem item)
            _mediaPlayer.SetSpu(item.Id);
    }

    private void SpeedBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_mediaPlayer == null || SpeedBox.SelectedItem is not string label) return;
        if (float.TryParse(label.Replace("x", ""), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var rate))
        {
            _desiredRate = rate;
            _mediaPlayer.SetRate(rate);
        }
    }

    private void LoadSubBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaPlayer == null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Select Subtitle File",
            Filter = "Subtitle Files|*.srt;*.ass;*.ssa;*.vtt;*.sub|All Files|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            _mediaPlayer.AddSlave(MediaSlaveType.Subtitle, new Uri(dlg.FileName).AbsoluteUri, true);
            Dispatcher.BeginInvoke(RefreshTracks, DispatcherPriority.Background);
        }
    }

    private void Root_KeyDown(object sender, KeyEventArgs e)
    {
        if (AudioTrackBox.IsDropDownOpen || SubtitleBox.IsDropDownOpen || SpeedBox.IsDropDownOpen)
            return;
        switch (e.Key)
        {
            case Key.Space:
                TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Left:
                SeekByMs(-10_000);
                e.Handled = true;
                break;
            case Key.Right:
                SeekByMs(10_000);
                e.Handled = true;
                break;
            case Key.Up:
                VolumeSlider.Value = Math.Min(150, VolumeSlider.Value + 5);
                e.Handled = true;
                break;
            case Key.Down:
                VolumeSlider.Value = Math.Max(0, VolumeSlider.Value - 5);
                e.Handled = true;
                break;
            case Key.M:
                MuteBtn_Click(sender, e);
                e.Handled = true;
                break;
            case Key.F:
            case Key.F11:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Escape:
                ExitFullscreenIfNeeded();
                e.Handled = true;
                break;
        }
    }

    public void Dispose()
    {
        StopPlaybackOnly();
        VlcVideoView.MediaPlayer = null;
        try { _mediaPlayer?.Dispose(); } catch { }
        try { _libVlc?.Dispose(); } catch { }
        _mediaPlayer = null;
        _libVlc = null;
    }
}
