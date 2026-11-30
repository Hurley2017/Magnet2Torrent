using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using MyTorrent.Controls;
using MyTorrent.Models;

namespace MyTorrent.Views;

public partial class PlayerWindow : Window
{
    private readonly Func<Task>? _stopStreamCallback;
    private readonly TaskCompletionSource _closedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _allowClose;
    private bool _isClosingStarted;
    private bool _isDisposed;

    private WindowStyle _savedWindowStyle = WindowStyle.SingleBorderWindow;
    private WindowState _savedWindowState = WindowState.Normal;
    private ResizeMode _savedResizeMode = ResizeMode.CanResize;

    public BuiltInPlayerControl EmbeddedPlayer => PlayerControl;
    public bool HasStoppedStreamOnClose { get; private set; }

    public event Action<MediaFileOption>? TrackSwitchRequested;

    public PlayerWindow(Func<Task>? stopStreamCallback = null)
    {
        InitializeComponent();
        _stopStreamCallback = stopStreamCallback;

        PlayerControl.CloseRequested += () => Close();
        PlayerControl.FullscreenChanged += SetFullscreenMode;
        PlayerControl.TrackSwitchRequested += nextTrack => TrackSwitchRequested?.Invoke(nextTrack);

        SourceInitialized += PlayerWindow_SourceInitialized;
        Loaded += (_, _) => PlayerControl.FocusPlayerSurface();
        Activated += (_, _) => PlayerControl.FocusPlayerSurface();
        PreviewKeyDown += PlayerWindow_PreviewKeyDown;
        Closing += PlayerWindow_Closing;
        Closed += PlayerWindow_Closed;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void PlayerWindow_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var dark = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions
        }
    }

    private void PlayerWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        PlayerControl.HandleHostKeyDown(e);
    }

    public void ShowConnecting(string title)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "MyTorrent Player" : $"{title} — MyTorrent Player";
        PlayerControl.ShowConnecting(title);
    }

    public void UpdateStreamStats(string speedText, double bufferedPct)
    {
        PlayerControl.UpdateStreamStats(speedText, bufferedPct);
    }

    public async Task PlayStreamAsync(
        string displayTitle,
        string mediaUri,
        MediaFileOption currentFile,
        IReadOnlyList<MediaFileOption> playlist,
        IReadOnlyList<string> subtitleUris)
    {
        if (_isClosingStarted || _isDisposed) return;
        Title = $"{displayTitle} — {currentFile.Name}";
        await PlayerControl.PlayStreamAsync(displayTitle, mediaUri, currentFile, playlist, subtitleUris);
        PlayerControl.FocusPlayerSurface();
    }

    public void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        PlayerControl.FocusPlayerSurface();
    }

    public void SetFullscreenMode(bool fullscreen)
    {
        if (fullscreen)
        {
            _savedWindowStyle = WindowStyle;
            _savedWindowState = WindowState;
            _savedResizeMode = ResizeMode;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            ResizeMode = _savedResizeMode == 0 ? ResizeMode.CanResize : _savedResizeMode;
            WindowStyle = _savedWindowStyle == 0 ? WindowStyle.SingleBorderWindow : _savedWindowStyle;
            WindowState = _savedWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        }
        PlayerControl.FocusPlayerSurface();
    }

    private async void PlayerWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        e.Cancel = true;
        if (_isClosingStarted) return;
        _isClosingStarted = true;

        try
        {
            Hide();
            PlayerControl.ExitFullscreenIfNeeded();
            if (_stopStreamCallback != null)
            {
                try
                {
                    HasStoppedStreamOnClose = true;
                    await _stopStreamCallback();
                }
                catch
                {
                    // Ensure window always finishes closing even if stream teardown fails
                }
            }
            try
            {
                await PlayerControl.StopPlaybackAsync();
            }
            catch
            {
                // Ensure Dispose() in Closed still completes safely
            }
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    public async Task CloseAndWaitAsync()
    {
        Close();
        await _closedTcs.Task;
    }

    private void PlayerWindow_Closed(object? sender, EventArgs e)
    {
        DisposeControlSafe();
        _closedTcs.TrySetResult();
    }

    private void DisposeControlSafe()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        PlayerControl.Dispose();
    }
}
