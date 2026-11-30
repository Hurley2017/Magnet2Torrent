using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using MyTorrent.Models;
using Microsoft.Win32;

namespace MyTorrent.Controls;

public sealed class TrackItem
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
}

public partial class BuiltInPlayerControl : UserControl, IDisposable
{
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _hideHudTimer;
    private readonly DispatcherTimer _osdTimer;
    private readonly RotateTransform _spinnerTransform = new(0);
    private readonly DoubleAnimation _spinnerAnim = new(0, 360, new Duration(TimeSpan.FromMilliseconds(950)))
    {
        RepeatBehavior = RepeatBehavior.Forever
    };
    private LibVLC? _libVlc;
    private LibVLCSharp.Shared.MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;

    private bool _isDraggingSeek;
    private bool _suppressTrackEvents;
    private bool _isFullscreen;
    private bool _isConnectingPhase;
    private bool _disposed;
    private readonly object _vlcSync = new();
    private Task _pendingStopTask = Task.CompletedTask;
    private Window? _hookedForegroundWindow;
    private int _desiredVolume = 100;
    private bool _desiredMute;
    private float _desiredBrightness = 1.0f;
    private float _desiredRate = 1.0f;
    private Win32Point _lastCursorPos = new() { X = int.MinValue, Y = int.MinValue };

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Win32Point lpPoint);

    private IReadOnlyList<MediaFileOption> _playlist = [];
    private int _currentTrackPos = -1;

    public event Action? CloseRequested;
    public event Action<bool>? FullscreenChanged;
    public event Action<MediaFileOption>? TrackSwitchRequested;

    public BuiltInPlayerControl()
    {
        InitializeComponent();

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _uiTimer.Tick += UiTimer_Tick;

        _hideHudTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3.2)
        };
        _hideHudTimer.Tick += (_, _) =>
        {
            if (TopHud.IsMouseOver || BottomHud.IsMouseOver || AudioTrackBox.IsDropDownOpen || SubtitleBox.IsDropDownOpen || _isDraggingSeek)
            {
                _hideHudTimer.Stop();
                _hideHudTimer.Start();
                return;
            }
            _hideHudTimer.Stop();
            if (_mediaPlayer?.IsPlaying == true)
            {
                TopHud.Visibility = Visibility.Collapsed;
                BottomHud.Visibility = Visibility.Collapsed;
            }
        };

        _osdTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1300)
        };
        _osdTimer.Tick += (_, _) =>
        {
            _osdTimer.Stop();
            OsdToast.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            EnsureVlcInitialized();
            AttachForegroundWindowKeys();
            FocusPlayerSurface();
        };
        PreviewKeyDown += (_, e) => HandleHostKeyDown(e);
        SpinnerArc.RenderTransform = _spinnerTransform;
    }

    public void FocusPlayerSurface()
    {
        if (_disposed) return;
        OverlayRoot.Focus();
        Keyboard.Focus(OverlayRoot);
    }

    private void AttachForegroundWindowKeys()
    {
        var fg = Window.GetWindow(OverlayRoot);
        if (fg != null && !ReferenceEquals(fg, _hookedForegroundWindow))
        {
            if (_hookedForegroundWindow != null)
                _hookedForegroundWindow.PreviewKeyDown -= ForegroundWindow_PreviewKeyDown;
            _hookedForegroundWindow = fg;
            _hookedForegroundWindow.PreviewKeyDown += ForegroundWindow_PreviewKeyDown;
        }
    }

    private void ForegroundWindow_PreviewKeyDown(object sender, KeyEventArgs e) => HandleHostKeyDown(e);

    private void OverlayRoot_PreviewKeyDown(object sender, KeyEventArgs e) => HandleHostKeyDown(e);

    private void TrackBox_DropDownClosed(object? sender, EventArgs e) => FocusPlayerSurface();

    private void EnsureVlcInitialized()
    {
        if (_disposed || (_libVlc != null && _mediaPlayer != null)) return;

        Core.Initialize();
        _libVlc = new LibVLC("--no-video-title-show", "--http-reconnect", "--network-caching=1200", "--file-caching=600");
        _mediaPlayer = new LibVLCSharp.Shared.MediaPlayer(_libVlc);

        _mediaPlayer.Playing += (_, _) => OnVlcUi(OnMediaPlaying);
        _mediaPlayer.Paused += (_, _) => OnVlcUi(() =>
        {
            PlayPauseBtn.Content = "Play";
            WakeHud();
        });
        _mediaPlayer.Stopped += (_, _) => OnVlcUi(() =>
        {
            PlayPauseBtn.Content = "Play";
            HideBuffering();
        });
        _mediaPlayer.EndReached += (_, _) => OnVlcUi(OnMediaEnded);
        _mediaPlayer.Buffering += (_, args) => OnVlcUi(() =>
        {
            var pct = Math.Clamp((int)Math.Round(args.Cache), 0, 100);
            if (args.Cache < 99.5f)
            {
                ShowBuffering("Buffering stream…", pct);
            }
            else
            {
                _isConnectingPhase = false;
                HideBuffering();
            }
        });
        _mediaPlayer.EncounteredError += (_, _) => OnVlcUi(() =>
        {
            _isConnectingPhase = false;
            HideBuffering();
            ShowOsd("Playback error — check swarm peers or media format");
            WakeHud();
        });
        _mediaPlayer.ESAdded += (_, _) => OnVlcUi(RefreshTracks);

        VlcVideoView.MediaPlayer = _mediaPlayer;
    }

    private void OnVlcUi(Action action)
    {
        if (_disposed || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || _mediaPlayer == null) return;
            action();
        });
    }

    public void ShowConnecting(string title)
    {
        EnsureVlcInitialized();
        _isConnectingPhase = true;
        TitleText.Text = title;
        StreamStatsText.Text = "Connecting to swarm…";
        TrackBadgeText.Visibility = Visibility.Collapsed;
        PrevTrackBtn.Visibility = Visibility.Collapsed;
        NextTrackBtn.Visibility = Visibility.Collapsed;
        ShowBuffering("Connecting to peers…", 0);
        _uiTimer.Start();
        WakeHud();
    }

    public void UpdateStreamStats(string statsText, double bufferedPct = 0)
    {
        StreamStatsText.Text = statsText;
        if (_isConnectingPhase && BufferingOverlay.Visibility == Visibility.Visible)
        {
            BufferingPctText.Text = $"{Math.Clamp((int)Math.Round(bufferedPct), 0, 99)}%";
        }
    }

    public async Task PlayStreamAsync(
        string displayTitle,
        string mediaUri,
        MediaFileOption currentFile,
        IReadOnlyList<MediaFileOption> playlist,
        IReadOnlyList<string> subtitleUris)
    {
        await StopPlaybackAsync();
        if (_disposed) return;

        EnsureVlcInitialized();
        AttachForegroundWindowKeys();
        FocusPlayerSurface();
        if (_libVlc == null || _mediaPlayer == null) return;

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

        TitleText.Text = $"{displayTitle} — {currentFile.Name}";
        if (playlist.Count > 1 && _currentTrackPos >= 0)
        {
            TrackBadgeText.Text = $"TRACK {_currentTrackPos + 1}/{playlist.Count}";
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

        _isConnectingPhase = false;
        ShowBuffering("Buffering stream…", 0);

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

    public Task StopPlaybackAsync()
    {
        _uiTimer.Stop();
        _hideHudTimer.Stop();
        _osdTimer.Stop();
        OsdToast.Visibility = Visibility.Collapsed;
        _isConnectingPhase = false;
        SeekSlider.Value = 0;
        ElapsedText.Text = "00:00";
        DurationText.Text = "00:00";
        AudioTrackBox.ItemsSource = null;
        SubtitleBox.ItemsSource = null;
        HideBuffering();

        lock (_vlcSync)
        {
            var mp = _mediaPlayer;
            var media = _currentMedia;
            _currentMedia = null;

            var prevTask = _pendingStopTask;
            if (mp == null && media == null)
                return prevTask;

            var needsStop = false;
            if (mp != null)
            {
                try
                {
                    needsStop = media != null || mp.IsPlaying ||
                        mp.State is VLCState.Playing or VLCState.Paused or VLCState.Opening or VLCState.Buffering;
                }
                catch
                {
                    needsStop = false;
                }
            }

            if (!needsStop && media == null)
                return prevTask;

            _pendingStopTask = Task.Run(async () =>
            {
                try { await prevTask.ConfigureAwait(false); } catch { }
                if (needsStop && mp != null)
                {
                    try { mp.Stop(); } catch { }
                }
                if (media != null)
                {
                    try { media.Dispose(); } catch { }
                }
            });
            return _pendingStopTask;
        }
    }

    public void StopPlaybackOnly() => _ = StopPlaybackAsync();

    private void OnMediaPlaying()
    {
        if (_mediaPlayer == null) return;
        _isConnectingPhase = false;
        HideBuffering();
        PlayPauseBtn.Content = "Pause";

        _mediaPlayer.Mute = _desiredMute;
        _mediaPlayer.Volume = _desiredVolume;
        ApplyBrightness();
        _mediaPlayer.SetRate(_desiredRate);
        RefreshTracks();
        WakeHud();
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
                Name = string.IsNullOrWhiteSpace(t.Name) ? $"Audio {t.Id}" : t.Name
            }).ToList();
            AudioTrackBox.ItemsSource = audioItems;
            var curAudio = _mediaPlayer.AudioTrack;
            AudioTrackBox.SelectedItem = audioItems.FirstOrDefault(a => a.Id == curAudio) ?? audioItems.FirstOrDefault();

            var spuDescs = _mediaPlayer.SpuDescription ?? Array.Empty<TrackDescription>();
            var subItems = spuDescs.Select(s => new TrackItem
            {
                Id = s.Id,
                Name = string.IsNullOrWhiteSpace(s.Name) ? $"Sub {s.Id}" : s.Name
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
            // Ignore before video output is created
        }
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        // Global Win32 cursor safety net: detects movement even across child HWND boundaries
        try
        {
            if (GetCursorPos(out var screenPt))
            {
                if (_lastCursorPos.X != int.MinValue &&
                    (Math.Abs(screenPt.X - _lastCursorPos.X) > 4 || Math.Abs(screenPt.Y - _lastCursorPos.Y) > 4))
                {
                    var localPt = PointFromScreen(new Point(screenPt.X, screenPt.Y));
                    if (localPt.X >= 0 && localPt.Y >= 0 && localPt.X <= ActualWidth && localPt.Y <= ActualHeight)
                    {
                        if (TopHud.Visibility != Visibility.Visible || BottomHud.Visibility != Visibility.Visible)
                            WakeHud();
                    }
                }
                _lastCursorPos = screenPt;
            }
        }
        catch
        {
            // Ignore when visual is not mounted
        }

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

    private void ShowBuffering(string label, int percent)
    {
        BufferingLabelText.Text = label;
        BufferingPctText.Text = $"{Math.Clamp(percent, 0, 100)}%";
        if (BufferingOverlay.Visibility != Visibility.Visible)
        {
            BufferingOverlay.Visibility = Visibility.Visible;
            _spinnerTransform.BeginAnimation(RotateTransform.AngleProperty, _spinnerAnim);
        }
    }

    private void HideBuffering()
    {
        if (BufferingOverlay.Visibility == Visibility.Visible)
        {
            _spinnerTransform.BeginAnimation(RotateTransform.AngleProperty, null);
            BufferingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowOsd(string message)
    {
        OsdToastText.Text = message;
        OsdToast.Visibility = Visibility.Visible;
        _osdTimer.Stop();
        _osdTimer.Start();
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

    private bool IsVideoSurfaceClick(object? originalSource)
    {
        if (ReferenceEquals(originalSource, OverlayRoot))
            return true;

        var current = originalSource as DependencyObject;
        while (current != null && !ReferenceEquals(current, OverlayRoot))
        {
            if (ReferenceEquals(current, TopHud) ||
                ReferenceEquals(current, BottomHud) ||
                ReferenceEquals(current, BufferingOverlay) ||
                ReferenceEquals(current, OsdToast))
            {
                return false;
            }
            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return ReferenceEquals(current, OverlayRoot);
    }

    private void OverlayRoot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => ProcessOverlayMouseDown(e.OriginalSource, e.ClickCount);

    public void ProcessOverlayMouseDown(object? originalSource, int clickCount)
    {
        FocusPlayerSurface();
        WakeHud();
        if (!IsVideoSurfaceClick(originalSource))
            return;

        if (clickCount == 2)
        {
            ToggleFullscreen();
        }
        else
        {
            TogglePlayPause();
        }
    }

    private void TogglePlayPause()
    {
        if (_mediaPlayer == null) return;
        if (_mediaPlayer.IsPlaying)
        {
            _mediaPlayer.Pause();
            ShowOsd("Paused");
        }
        else
        {
            _mediaPlayer.Play();
            ShowOsd("Playing");
        }
        WakeHud();
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        TopFullscreenBtn.Content = _isFullscreen ? "Exit Fullscreen" : "Fullscreen";
        BottomFullscreenBtn.Content = _isFullscreen ? "><" : "[ ]";
        FullscreenChanged?.Invoke(_isFullscreen);
        ShowOsd(_isFullscreen ? "Fullscreen" : "Windowed");
        WakeHud();
    }

    public void ExitFullscreenIfNeeded()
    {
        if (!_isFullscreen) return;
        _isFullscreen = false;
        TopFullscreenBtn.Content = "Fullscreen";
        BottomFullscreenBtn.Content = "[ ]";
        FullscreenChanged?.Invoke(false);
    }

    private void SeekByMs(long deltaMs)
    {
        if (_mediaPlayer == null || _mediaPlayer.Length <= 0) return;
        var next = Math.Clamp(_mediaPlayer.Time + deltaMs, 0, Math.Max(0, _mediaPlayer.Length - 500));
        _mediaPlayer.Time = next;
        SeekSlider.Value = next;
        ElapsedText.Text = FormatTime(next);
        var secs = deltaMs / 1000;
        ShowOsd(secs >= 0 ? $"+{secs}s ({ElapsedText.Text})" : $"{secs}s ({ElapsedText.Text})");
        WakeHud();
    }

    private void AdjustBrightness(float delta)
    {
        _desiredBrightness = Math.Clamp(_desiredBrightness + delta, 0.50f, 1.80f);
        ApplyBrightness();
        ShowOsd($"Brightness: {Math.Round(_desiredBrightness * 100)}%");
    }

    private void AdjustRate(float delta)
    {
        if (_mediaPlayer == null) return;
        _desiredRate = delta == 0 ? 1.0f : Math.Clamp(_desiredRate + delta, 0.5f, 2.0f);
        _mediaPlayer.SetRate(_desiredRate);
        ShowOsd($"Speed: {_desiredRate:0.00}x");
    }

    private void CycleComboBox(ComboBox box, string label)
    {
        if (box.Items.Count <= 1) return;
        var nextIdx = (box.SelectedIndex + 1) % box.Items.Count;
        box.SelectedIndex = nextIdx;
        if (box.SelectedItem is TrackItem item)
            ShowOsd($"{label}: {item.Name}");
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
        ShowOsd(_desiredMute ? "Muted" : $"Volume: {_desiredVolume}%");
        WakeHud();
    }

    private void AudioTrackBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTrackEvents || _mediaPlayer == null) return;
        if (AudioTrackBox.SelectedItem is TrackItem item)
        {
            _mediaPlayer.SetAudioTrack(item.Id);
            ShowOsd($"Audio: {item.Name}");
        }
    }

    private void SubtitleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTrackEvents || _mediaPlayer == null) return;
        if (SubtitleBox.SelectedItem is TrackItem item)
        {
            _mediaPlayer.SetSpu(item.Id);
            ShowOsd($"Subtitle: {item.Name}");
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
            ShowOsd($"Loaded: {System.IO.Path.GetFileName(dlg.FileName)}");
        }
    }

    public void HandleHostKeyDown(KeyEventArgs e)
    {
        if (e.Handled) return;
        if (AudioTrackBox.IsDropDownOpen || SubtitleBox.IsDropDownOpen)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        switch (key)
        {
            case Key.Space:
                TogglePlayPause();
                e.Handled = true;
                break;

            case Key.Left:
                SeekByMs(ctrl ? -60_000 : shift ? -3_000 : -10_000);
                e.Handled = true;
                break;

            case Key.Right:
                SeekByMs(ctrl ? 60_000 : shift ? 3_000 : 10_000);
                e.Handled = true;
                break;

            case Key.Up:
                if (shift)
                {
                    AdjustBrightness(0.10f);
                }
                else
                {
                    VolumeSlider.Value = Math.Min(150, VolumeSlider.Value + 5);
                    ShowOsd($"Volume: {(int)VolumeSlider.Value}%");
                }
                e.Handled = true;
                break;

            case Key.Down:
                if (shift)
                {
                    AdjustBrightness(-0.10f);
                }
                else
                {
                    VolumeSlider.Value = Math.Max(0, VolumeSlider.Value - 5);
                    ShowOsd($"Volume: {(int)VolumeSlider.Value}%");
                }
                e.Handled = true;
                break;

            case Key.R when shift:
                _desiredBrightness = 1.0f;
                ApplyBrightness();
                ShowOsd("Brightness: 100%");
                e.Handled = true;
                break;

            case Key.M:
                MuteBtn_Click(this, e);
                e.Handled = true;
                break;

            case Key.F:
            case Key.F11:
                ToggleFullscreen();
                e.Handled = true;
                break;

            case Key.Escape:
                if (_isFullscreen)
                {
                    ExitFullscreenIfNeeded();
                    ShowOsd("Windowed");
                }
                else
                {
                    WakeHud();
                }
                e.Handled = true;
                break;

            case Key.B:
                CycleComboBox(AudioTrackBox, "Audio");
                e.Handled = true;
                break;

            case Key.V:
                CycleComboBox(SubtitleBox, "Subtitle");
                e.Handled = true;
                break;

            case Key.OemOpenBrackets:
                AdjustRate(-0.25f);
                e.Handled = true;
                break;

            case Key.OemCloseBrackets:
                AdjustRate(0.25f);
                e.Handled = true;
                break;

            case Key.OemPlus:
            case Key.Add:
                AdjustRate(0f);
                e.Handled = true;
                break;

            case Key.S:
                ExitFullscreenIfNeeded();
                CloseRequested?.Invoke();
                e.Handled = true;
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _uiTimer.Stop();
        _hideHudTimer.Stop();
        _osdTimer.Stop();
        if (_hookedForegroundWindow != null)
        {
            _hookedForegroundWindow.PreviewKeyDown -= ForegroundWindow_PreviewKeyDown;
            _hookedForegroundWindow = null;
        }

        VlcVideoView.MediaPlayer = null;

        LibVLCSharp.Shared.MediaPlayer? mp;
        Media? media;
        LibVLC? vlc;
        Task pending;
        lock (_vlcSync)
        {
            pending = _pendingStopTask;
            mp = _mediaPlayer;
            media = _currentMedia;
            vlc = _libVlc;
            _mediaPlayer = null;
            _currentMedia = null;
            _libVlc = null;
            _pendingStopTask = Task.CompletedTask;
        }

        if (!pending.IsCompleted)
        {
            try { pending.Wait(5000); } catch { }
        }

        if (pending.IsCompleted)
        {
            DisposeNativeVlc(mp, media, vlc);
        }
        else
        {
            // Never touch native LibVLC handles concurrently while an in-flight mp.Stop() task is still running
            _ = pending.ContinueWith(_ => DisposeNativeVlc(mp, media, vlc), TaskScheduler.Default);
        }
    }

    private static void DisposeNativeVlc(LibVLCSharp.Shared.MediaPlayer? mp, Media? media, LibVLC? vlc)
    {
        if (mp != null)
        {
            try
            {
                if (mp.IsPlaying || mp.State is VLCState.Playing or VLCState.Paused or VLCState.Opening or VLCState.Buffering)
                    mp.Stop();
            }
            catch { }
            try { mp.Dispose(); } catch { }
        }
        try { media?.Dispose(); } catch { }
        try { vlc?.Dispose(); } catch { }
    }
}
