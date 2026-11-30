using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.Views;
using Microsoft.Win32;

namespace MyTorrent;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService = new();
    private readonly SearchService _searchService = new();
    private readonly TorrentEngineService _torrentEngine;
    private readonly SystemTrayService _trayService;
    private readonly AppSettings _settings;

    private readonly SearchNavigationHistory _history = new();
    private readonly Dictionary<string, SearchResponse> _searchCache = new(StringComparer.OrdinalIgnoreCase);

    private SearchResponse? _currentSearchData;
    private List<TorrentResult> _currentResults = new();
    private TorrentResult? _lastNonStreamableItem;
    private int _currentPage = 1;
    private int _pageSize = 7;
    private string? _pendingExternalMagnet;
    private CancellationTokenSource? _streamCts;
    private ActiveStreamHandle? _currentStream;
    private PlayerWindow? _playerWindow;
    private string? _activeStreamTitle;
    private bool _showingDownloads;
    private bool _closedToTrayForPlayer;
    private bool _forceClosing;
    private bool _isShuttingDown;

    public MainWindow(string? initialMagnet = null)
    {
        InitializeComponent();
        _pendingExternalMagnet = initialMagnet;
        _settings = _settingsService.Load();
        _torrentEngine = new TorrentEngineService(_settingsService);
        _trayService = new SystemTrayService();

        _trayService.RestoreRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
        _trayService.RestorePlayerRequested += () => Dispatcher.BeginInvoke(() => _playerWindow?.BringToFront());
        _trayService.PauseAllRequested += () => Dispatcher.BeginInvoke(async () =>
        {
            await _torrentEngine.PauseAllActiveDownloadsAsync();
            _trayService.UpdateDownloadCount(_torrentEngine.ActiveDownloadCount);
        });
        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(async () => await ShutdownCompletelyAsync());

        DownloadsListControl.ItemsSource = _torrentEngine.Downloads;
        ((INotifyCollectionChanged)_torrentEngine.Downloads).CollectionChanged += (_, _) => UpdateDownloadsTabBadge();
        UpdateFolderDisplay();

        _torrentEngine.ActiveStreamStatsUpdated += snap => Dispatcher.BeginInvoke(() =>
            _playerWindow?.UpdateStreamStats(snap.SpeedText, snap.BufferedPct));
        _torrentEngine.EngineError += msg => Dispatcher.BeginInvoke(() => ShowAlert(msg));

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        SizeChanged += MainWindow_SizeChanged;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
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

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        SyncConsentState();
        await _torrentEngine.InitializeAsync();
        UpdateDownloadsTabBadge();

        if (!string.IsNullOrWhiteSpace(_pendingExternalMagnet) && _settings.TermsAccepted)
        {
            var mag = _pendingExternalMagnet;
            _pendingExternalMagnet = null;
            await HandleExternalMagnetAsync(mag);
        }
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_forceClosing) return;

        // Keep spawned video player alive and minimize main window to system tray while video is playing
        if (_playerWindow != null)
        {
            e.Cancel = true;
            _closedToTrayForPlayer = true;
            Hide();
            _trayService.ShowInTrayForPlayer(_activeStreamTitle, _torrentEngine.ActiveDownloadCount, showBalloon: true);
            return;
        }

        // Video player is not active: close cleanly without hiding to system tray
        e.Cancel = true;
        await ShutdownCompletelyAsync();
    }

    public void RestoreFromTray()
    {
        _closedToTrayForPlayer = false;
        _trayService.HideTrayIcon();
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private async Task ShutdownCompletelyAsync()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        _closedToTrayForPlayer = false;
        try
        {
            await ClosePlayerWindowAsync();
            await _torrentEngine.StopActiveStreamAsync();
            _trayService.Dispose();
            await _torrentEngine.DisposeAsync();
        }
        finally
        {
            _forceClosing = true;
            Close();
        }
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var next = ComputeDynamicPageSize();
        if (next != _pageSize)
        {
            var anchor = (_currentPage - 1) * _pageSize;
            _pageSize = next;
            _currentPage = Math.Max(1, anchor / next + 1);
            RenderSearchResults();
        }
    }

    private int ComputeDynamicPageSize()
    {
        var chrome = _currentSearchData?.Media != null ? 360.0 : 320.0;
        var rowHeight = 112.0;
        var available = Math.Max(340.0, ActualHeight - chrome);
        return Math.Clamp((int)Math.Floor(available / rowHeight), 4, 15);
    }

    private void SyncConsentState()
    {
        TermsGatePanel.Visibility = _settings.TermsAccepted ? Visibility.Collapsed : Visibility.Visible;
        RevokeConsentRow.Visibility = _settings.TermsAccepted ? Visibility.Visible : Visibility.Collapsed;
        SearchTabBtn.Visibility = _settings.TermsAccepted ? Visibility.Visible : Visibility.Collapsed;
        DownloadsTabBtn.Visibility = _settings.TermsAccepted ? Visibility.Visible : Visibility.Collapsed;

        if (!_settings.TermsAccepted)
        {
            SearchWorkspacePanel.Visibility = Visibility.Collapsed;
            DownloadsWorkspacePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            SwitchToTab(_showingDownloads);
        }
    }

    private void SwitchToTab(bool showDownloads)
    {
        _showingDownloads = showDownloads;
        SearchWorkspacePanel.Visibility = showDownloads ? Visibility.Collapsed : Visibility.Visible;
        DownloadsWorkspacePanel.Visibility = showDownloads ? Visibility.Visible : Visibility.Collapsed;

        SearchTabBtn.Style = (Style)FindResource(showDownloads ? "SecondaryButtonStyle" : "PrimaryRedButtonStyle");
        DownloadsTabBtn.Style = (Style)FindResource(showDownloads ? "PrimaryRedButtonStyle" : "SecondaryButtonStyle");
        UpdateBackVisibility();
    }

    private void UpdateDownloadsTabBadge()
    {
        var count = _torrentEngine.Downloads.Count;
        DownloadsTabBtn.Content = $"Downloads ({count})";
        EmptyDownloadsBox.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _trayService?.UpdateDownloadCount(_torrentEngine.ActiveDownloadCount);
    }

    private void UpdateFolderDisplay()
    {
        Directory.CreateDirectory(_settings.DownloadDirectory);
        DownloadFolderText.Text = _settings.DownloadDirectory;
    }

    private void UpdateBackVisibility()
    {
        BackNavBtn.Visibility = !_showingDownloads && (_currentSearchData != null || _history.Count > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ─── Consent Actions ─────────────────────────────────────────────────────

    private void AcceptTermsCheck_Changed(object sender, RoutedEventArgs e)
    {
        AcceptTermsBtn.IsEnabled = AcceptTermsCheck.IsChecked == true;
    }

    private async void AcceptTermsBtn_Click(object sender, RoutedEventArgs e)
    {
        _settings.TermsAccepted = true;
        _settingsService.Save(_settings);
        SyncConsentState();
        SearchInputBox.Focus();

        if (!string.IsNullOrWhiteSpace(_pendingExternalMagnet))
        {
            var mag = _pendingExternalMagnet;
            _pendingExternalMagnet = null;
            await HandleExternalMagnetAsync(mag);
        }
    }

    private void RevokeConsent_Click(object sender, RoutedEventArgs e)
    {
        _settings.TermsAccepted = false;
        _settingsService.Save(_settings);
        AcceptTermsCheck.IsChecked = false;
        AcceptTermsBtn.IsEnabled = false;
        GoHome();
        SyncConsentState();
    }

    // ─── Navigation & Search ─────────────────────────────────────────────────

    private void SearchTabBtn_Click(object sender, RoutedEventArgs e) => SwitchToTab(false);
    private void DownloadsTabBtn_Click(object sender, RoutedEventArgs e) => SwitchToTab(true);

    private void HomeBrandBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.TermsAccepted) return;
        GoHome();
        SwitchToTab(false);
    }

    private void BackNavBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count > 0)
        {
            var prev = _history.Pop();
            SearchInputBox.Text = prev.Data?.Query ?? prev.Query;
            _currentSearchData = prev.Data;
            _currentResults = prev.Data?.Results ?? new List<TorrentResult>();
            _currentPage = 1;
            _pageSize = ComputeDynamicPageSize();
            HideAlert();
            RenderSearchResults();
            UpdateBackVisibility();
            return;
        }
        GoHome();
    }

    private void GoHome()
    {
        _history.Clear();
        _currentSearchData = null;
        _currentResults = new List<TorrentResult>();
        _currentPage = 1;
        SearchInputBox.Text = string.Empty;
        HideAlert();
        RenderSearchResults();
        UpdateBackVisibility();
    }

    private void GitHubBtn_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://github.com/Hurley2017/Magnet2Torrent") { UseShellExecute = true });
    }

    private void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchInputBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SearchInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ExecuteSearchAsync(SearchInputBox.Text);
        }
    }

    private void SearchSubmitBtn_Click(object sender, RoutedEventArgs e)
    {
        _ = ExecuteSearchAsync(SearchInputBox.Text);
    }

    private async Task ExecuteSearchAsync(string rawQuery)
    {
        var query = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query) || !_settings.TermsAccepted) return;

        SwitchToTab(false);
        HideAlert();
        _history.RecordNavigation(query, _currentSearchData);
        SearchInputBox.Text = query;

        if (_searchCache.TryGetValue(query, out var cached))
        {
            _currentSearchData = cached;
            _currentResults = cached.Results;
            _currentPage = 1;
            _pageSize = ComputeDynamicPageSize();
            RenderSearchResults();
            UpdateBackVisibility();
            return;
        }

        SearchSubmitBtn.IsEnabled = false;
        SearchSubmitBtn.Content = "Searching…";
        HomeRosterPanel.Visibility = Visibility.Collapsed;
        SplitResultsPanel.Visibility = Visibility.Collapsed;
        SearchLoadingPanel.Visibility = Visibility.Visible;

        try
        {
            var data = await _searchService.SearchAllAsync(query);
            _searchCache[query] = data;
            _currentSearchData = data;
            _currentResults = data.Results;
            _currentPage = 1;
            _pageSize = ComputeDynamicPageSize();
        }
        catch (Exception ex)
        {
            ShowAlert($"Search error: {ex.Message}");
        }
        finally
        {
            SearchSubmitBtn.IsEnabled = true;
            SearchSubmitBtn.Content = "Search";
            SearchLoadingPanel.Visibility = Visibility.Collapsed;
            RenderSearchResults();
            UpdateBackVisibility();
        }
    }

    private void RenderSearchResults()
    {
        if (_currentSearchData == null)
        {
            HomeRosterPanel.Visibility = Visibility.Visible;
            SplitResultsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        HomeRosterPanel.Visibility = Visibility.Collapsed;
        SplitResultsPanel.Visibility = Visibility.Visible;

        RenderMediaDossier(_currentSearchData.Media);
        SourceLedgerControl.ItemsSource = _currentSearchData.ProviderStats;
        SearchDurationText.Text = $"{_currentSearchData.DurationMs}ms";

        var total = _currentResults.Count;
        if (total == 0)
        {
            NoResultsBox.Visibility = Visibility.Visible;
            NoResultsTitle.Text = $"No results found for \"{_currentSearchData.Query}\"";
            MatchedGroupPanel.Visibility = Visibility.Collapsed;
            OthersGroupPanel.Visibility = Visibility.Collapsed;
            PaginationBar.Visibility = Visibility.Collapsed;
            return;
        }

        NoResultsBox.Visibility = Visibility.Collapsed;
        var totalPages = Math.Max(1, (int)Math.Ceiling((double)total / _pageSize));
        _currentPage = Math.Clamp(_currentPage, 1, totalPages);
        var startIdx = (_currentPage - 1) * _pageSize;
        var endIdx = Math.Min(startIdx + _pageSize, total);

        var pageSlice = new List<TorrentResult>();
        for (var i = startIdx; i < endIdx; i++)
        {
            var item = _currentResults[i];
            item.RankText = (i + 1).ToString("D2");
            pageSlice.Add(item);
        }

        var totalMatched = _currentSearchData.Media != null ? _currentResults.Count(r => r.IsExactMatch) : 0;
        if (_currentSearchData.Media != null && totalMatched > 0)
        {
            var matchedPage = pageSlice.Where(r => r.IsExactMatch).ToList();
            var othersPage = pageSlice.Where(r => !r.IsExactMatch).ToList();

            MatchedGroupPanel.Visibility = matchedPage.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MatchedHeadingText.Text = $"MATCHED: {_currentSearchData.Media.Name.ToUpperInvariant()} // {totalMatched} TOTAL";
            MatchedResultsControl.ItemsSource = matchedPage;

            OthersGroupPanel.Visibility = othersPage.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            OthersHeadingText.Text = $"REST OF SEARCH RESULTS // {total - totalMatched} TOTAL";
            OthersResultsControl.ItemsSource = othersPage;
        }
        else
        {
            MatchedGroupPanel.Visibility = Visibility.Collapsed;
            OthersGroupPanel.Visibility = Visibility.Visible;
            OthersHeadingText.Text = $"RESULTS // {total} SHOWN OF {_currentSearchData.TotalRawHits} FETCHED";
            OthersResultsControl.ItemsSource = pageSlice;
        }

        RenderPagination(startIdx, endIdx, total, totalPages);
        SearchScroll.ScrollToTop();
    }

    private void RenderMediaDossier(MediaMetadata? media)
    {
        if (media == null)
        {
            MediaDossierPanel.Visibility = Visibility.Collapsed;
            return;
        }

        MediaDossierPanel.Visibility = Visibility.Visible;
        MediaTypeHeader.Text = media.DossierHeader;

        if (!string.IsNullOrWhiteSpace(media.RatingBadge))
        {
            MediaRatingBadge.Visibility = Visibility.Visible;
            MediaRatingText.Text = media.RatingBadge;
        }
        else
        {
            MediaRatingBadge.Visibility = Visibility.Collapsed;
        }

        MediaNameText.Text = media.Name;
        MediaSummaryText.Text = media.SummaryLine;
        MediaGenresControl.ItemsSource = media.Genres.Take(4).ToList();

        if (!string.IsNullOrWhiteSpace(media.Poster) && Uri.TryCreate(media.Poster, UriKind.Absolute, out var posterUri))
        {
            try
            {
                MediaPosterImage.Source = new BitmapImage(posterUri);
                MediaPosterImage.Visibility = Visibility.Visible;
            }
            catch
            {
                MediaPosterImage.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            MediaPosterImage.Visibility = Visibility.Collapsed;
        }

        MediaDescText.Text = media.Description ?? string.Empty;
        MediaDescText.Visibility = string.IsNullOrWhiteSpace(media.Description) ? Visibility.Collapsed : Visibility.Visible;

        MediaCreditsText.Text = media.CreditsLine;
        MediaCreditsText.Visibility = string.IsNullOrWhiteSpace(media.CreditsLine) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderPagination(int startIdx, int endIdx, int total, int totalPages)
    {
        PaginationBar.Visibility = Visibility.Visible;
        PaginationInfoText.Text = $"SHOWING {startIdx + 1}–{endIdx} OF {total} ({_pageSize}/SCREEN)";
        PaginationButtonsPanel.Children.Clear();

        var prevBtn = new Button
        {
            Content = "Prev",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            IsEnabled = _currentPage > 1,
            Margin = new Thickness(0, 0, 5, 0),
            Padding = new Thickness(10, 5, 10, 5)
        };
        prevBtn.Click += (_, _) =>
        {
            _currentPage = Math.Max(1, _currentPage - 1);
            RenderSearchResults();
        };
        PaginationButtonsPanel.Children.Add(prevBtn);

        foreach (var entry in GetPageNumbers(_currentPage, totalPages))
        {
            if (entry == null)
            {
                PaginationButtonsPanel.Children.Add(new TextBlock
                {
                    Text = "…",
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0)
                });
                continue;
            }

            var pageNum = entry.Value;
            var btn = new Button
            {
                Content = pageNum.ToString(),
                Style = (Style)FindResource(pageNum == _currentPage ? "PrimaryRedButtonStyle" : "SecondaryButtonStyle"),
                MinWidth = 34,
                Margin = new Thickness(0, 0, 5, 0),
                Padding = new Thickness(8, 5, 8, 5)
            };
            btn.Click += (_, _) =>
            {
                _currentPage = pageNum;
                RenderSearchResults();
            };
            PaginationButtonsPanel.Children.Add(btn);
        }

        var nextBtn = new Button
        {
            Content = "Next",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            IsEnabled = _currentPage < totalPages,
            Padding = new Thickness(10, 5, 10, 5)
        };
        nextBtn.Click += (_, _) =>
        {
            _currentPage = Math.Min(totalPages, _currentPage + 1);
            RenderSearchResults();
        };
        PaginationButtonsPanel.Children.Add(nextBtn);
    }

    private static List<int?> GetPageNumbers(int current, int total)
    {
        if (total <= 7) return Enumerable.Range(1, total).Select(i => (int?)i).ToList();
        var list = new List<int?> { 1 };
        var left = Math.Max(2, current - 1);
        var right = Math.Min(total - 1, current + 1);
        if (left > 2) list.Add(null);
        for (var p = left; p <= right; p++) list.Add(p);
        if (right < total - 1) list.Add(null);
        list.Add(total);
        return list;
    }

    // ─── Row Actions (Stream / Download / Copy) ──────────────────────────────

    private async Task<string?> ResolveMagnetForItemAsync(TorrentResult item)
    {
        if (!string.IsNullOrWhiteSpace(item.Magnet) && item.Magnet.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            return item.Magnet;
        if (string.IsNullOrWhiteSpace(item.Desc))
            throw new InvalidOperationException("No magnet link or detail URL available for this torrent.");

        var resolved = await _searchService.ResolveMagnetLinkAsync(item.Desc, item.Title);
        item.Magnet = resolved;
        return resolved;
    }

    private async void RowCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not TorrentResult item) return;
        HideAlert();
        btn.IsEnabled = false;
        try
        {
            var magnet = await ResolveMagnetForItemAsync(item);
            if (!string.IsNullOrWhiteSpace(magnet))
            {
                Clipboard.SetText(magnet);
                btn.Content = "Copied";
                await Task.Delay(1600);
                btn.Content = "Copy";
            }
        }
        catch (Exception ex)
        {
            ShowAlert($"Could not copy magnet link: {ex.Message}");
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private async void RowDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not TorrentResult item) return;
        HideAlert();
        btn.IsEnabled = false;
        try
        {
            var magnet = await ResolveMagnetForItemAsync(item);
            if (string.IsNullOrWhiteSpace(magnet)) return;

            await _torrentEngine.StartDownloadAsync(magnet, item.Title, _settings.DownloadDirectory);
            btn.Content = "Added ✓";
            await Task.Delay(1500);
            btn.Content = "Download";
        }
        catch (Exception ex)
        {
            ShowAlert($"Download failed: {ex.Message}");
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private async void RowStreamBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not TorrentResult item) return;
        HideAlert();
        btn.IsEnabled = false;
        try
        {
            var magnet = await ResolveMagnetForItemAsync(item);
            if (string.IsNullOrWhiteSpace(magnet)) return;
            await StartStreamInBuiltInPlayerAsync(magnet, item.Title, item);
        }
        catch (OperationCanceledException)
        {
            await ClosePlayerWindowAsync();
        }
        catch (Exception ex)
        {
            await ClosePlayerWindowAsync();
            ShowAlert($"Stream error: {ex.Message}", item);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private PlayerWindow EnsurePlayerWindow()
    {
        if (_playerWindow != null)
        {
            _playerWindow.BringToFront();
            return _playerWindow;
        }

        var pw = new PlayerWindow(StopStreamForPlayerCloseAsync);
        pw.TrackSwitchRequested += async nextTrack => await SwitchStreamTrackAsync(nextTrack);
        pw.Closed += async (_, _) => await OnPlayerWindowClosedAsync(pw);
        _playerWindow = pw;
        pw.Show();
        return pw;
    }

    private async Task StartStreamInBuiltInPlayerAsync(
        string magnetUri,
        string title,
        TorrentResult? sourceItem = null,
        int? preferredFileIndex = null)
    {
        _streamCts?.Cancel();
        _streamCts?.Dispose();
        _streamCts = new CancellationTokenSource();
        var ct = _streamCts.Token;

        _activeStreamTitle = title;
        var pw = EnsurePlayerWindow();
        pw.ShowConnecting(title);

        var handle = await _torrentEngine.StartStreamAsync(
            magnetUri,
            title,
            files => PromptSelectMediaFileAsync(title, files, ct),
            preferredFileIndex,
            ct);

        if (ct.IsCancellationRequested || _playerWindow == null || !ReferenceEquals(_playerWindow, pw))
        {
            await _torrentEngine.StopActiveStreamAsync();
            return;
        }

        if (handle == null)
        {
            await ClosePlayerWindowAsync();
            ShowAlert("No streamable video or audio files found in this torrent — use Download instead.", sourceItem);
            return;
        }

        _currentStream = handle;
        await pw.PlayStreamAsync(
            handle.Title,
            handle.StreamUri,
            handle.CurrentFile,
            handle.Playlist,
            handle.SubtitleUris);
    }

    private async Task SwitchStreamTrackAsync(MediaFileOption targetFile)
    {
        if (_currentStream == null) return;
        var magnet = string.IsNullOrWhiteSpace(_currentStream.MagnetUri)
            ? TorrentEngineService.BuildEnrichedMagnetUri(_currentStream.Manager)
            : _currentStream.MagnetUri;
        var title = _currentStream.Title;
        await StartStreamInBuiltInPlayerAsync(magnet, title, preferredFileIndex: targetFile.FileIndex);
    }

    private Task<MediaFileOption?> PromptSelectMediaFileAsync(
        string title,
        IReadOnlyList<MediaFileOption> options,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromResult<MediaFileOption?>(null);

        var picker = new FilePickerWindow(title, options);
        Window? owner = _playerWindow is { IsVisible: true } pw ? pw : (IsVisible ? this : null);
        if (owner != null)
            picker.Owner = owner;

        using var reg = ct.Register(() => Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (picker.IsVisible)
                    picker.DialogResult = false;
            }
            catch
            {
                try { picker.Close(); } catch { }
            }
        }));

        var ok = picker.ShowDialog();
        return Task.FromResult(ok == true ? picker.SelectedFile : null);
    }

    private async Task StopStreamForPlayerCloseAsync()
    {
        _streamCts?.Cancel();
        _currentStream = null;
        _activeStreamTitle = null;
        await _torrentEngine.StopActiveStreamAsync();
    }

    private async Task OnPlayerWindowClosedAsync(PlayerWindow closedWindow)
    {
        var shouldStopStream = false;
        if (ReferenceEquals(_playerWindow, closedWindow))
        {
            _playerWindow = null;
            shouldStopStream = !closedWindow.HasStoppedStreamOnClose;
        }

        if (shouldStopStream)
            await StopStreamForPlayerCloseAsync();

        if (_closedToTrayForPlayer && !_isShuttingDown)
        {
            await ShutdownCompletelyAsync();
        }
    }

    private async Task ClosePlayerWindowAsync()
    {
        var pw = _playerWindow;
        _playerWindow = null;
        if (pw != null)
        {
            await pw.CloseAndWaitAsync();
            return;
        }
        await StopStreamForPlayerCloseAsync();
    }

    // ─── Downloads Tab Actions ───────────────────────────────────────────────

    private void ChangeFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose Download Folder",
            InitialDirectory = Directory.Exists(_settings.DownloadDirectory)
                ? _settings.DownloadDirectory
                : SettingsService.GetDefaultDownloadDirectory()
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _settings.DownloadDirectory = dlg.FolderName;
            _settingsService.Save(_settings);
            UpdateFolderDisplay();
        }
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_settings.DownloadDirectory);
        Process.Start(new ProcessStartInfo(_settings.DownloadDirectory) { UseShellExecute = true });
    }

    private void DirectMagnetBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        DirectMagnetPlaceholder.Visibility = string.IsNullOrEmpty(DirectMagnetBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void DirectMagnetDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        var raw = DirectMagnetBox.Text.Trim();
        if (!raw.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            ShowAlert("Please paste a valid magnet:? URI.");
            return;
        }
        try
        {
            await _torrentEngine.StartDownloadAsync(raw, null, _settings.DownloadDirectory);
            DirectMagnetBox.Text = string.Empty;
        }
        catch (Exception ex)
        {
            ShowAlert($"Could not start magnet download: {ex.Message}");
        }
    }

    private async void DirectMagnetStreamBtn_Click(object sender, RoutedEventArgs e)
    {
        var raw = DirectMagnetBox.Text.Trim();
        if (!raw.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            ShowAlert("Please paste a valid magnet:? URI.");
            return;
        }
        try
        {
            DirectMagnetBox.Text = string.Empty;
            await StartStreamInBuiltInPlayerAsync(raw, "Magnet Stream");
        }
        catch (OperationCanceledException)
        {
            await ClosePlayerWindowAsync();
        }
        catch (Exception ex)
        {
            await ClosePlayerWindowAsync();
            ShowAlert($"Stream error: {ex.Message}");
        }
    }

    private async void DownloadPlayBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        try
        {
            var item = _torrentEngine.Downloads.FirstOrDefault(d => d.Id == id);
            if (item == null) return;
            await StartStreamInBuiltInPlayerAsync(item.MagnetUri, item.Name);
        }
        catch (OperationCanceledException)
        {
            await ClosePlayerWindowAsync();
        }
        catch (Exception ex)
        {
            await ClosePlayerWindowAsync();
            ShowAlert($"Could not play downloaded item: {ex.Message}");
        }
    }

    private async void DownloadTogglePauseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        var item = _torrentEngine.Downloads.FirstOrDefault(d => d.Id == id);
        if (item == null) return;
        if (item.IsPaused) await _torrentEngine.ResumeDownloadAsync(id);
        else await _torrentEngine.PauseDownloadAsync(id);
    }

    private void DownloadOpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        var item = _torrentEngine.Downloads.FirstOrDefault(d => d.Id == id);
        if (item == null) return;
        var path = Directory.Exists(item.SaveDirectory) ? item.SaveDirectory : _settings.DownloadDirectory;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private async void DownloadRemoveBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id) return;
        var item = _torrentEngine.Downloads.FirstOrDefault(d => d.Id == id);
        if (item == null) return;

        var res = MessageBox.Show(
            $"Remove \"{item.Name}\" from Downloads?\n\nYes = Remove & DELETE downloaded files from disk\nNo = Remove from list only (keep files)\nCancel = Keep downloading",
            "Remove Torrent",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Cancel) return;
        await _torrentEngine.RemoveDownloadAsync(id, deleteData: res == MessageBoxResult.Yes);
    }

    // ─── External magnet:? Protocol Handler ──────────────────────────────────

    public void HandleExternalMagnet(string magnetUri)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();

        if (!_settings.TermsAccepted)
        {
            _pendingExternalMagnet = magnetUri;
            ShowAlert("Accept the Legal Disclaimer & Terms of Use first to open the magnet link.");
            return;
        }
        _ = HandleExternalMagnetAsync(magnetUri);
    }

    private async Task HandleExternalMagnetAsync(string magnetUri)
    {
        try
        {
            SwitchToTab(true);
            var choice = MessageBox.Show(
                "Open incoming magnet link in MyTorrent:\n\nYes = Download to your folder\nNo = Stream directly in Video Player\nCancel = Paste only",
                "Incoming Magnet Link",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Yes)
            {
                await _torrentEngine.StartDownloadAsync(magnetUri, null, _settings.DownloadDirectory);
            }
            else if (choice == MessageBoxResult.No)
            {
                await StartStreamInBuiltInPlayerAsync(magnetUri, "Magnet Stream");
            }
            else
            {
                DirectMagnetBox.Text = magnetUri;
            }
        }
        catch (OperationCanceledException)
        {
            await ClosePlayerWindowAsync();
        }
        catch (Exception ex)
        {
            await ClosePlayerWindowAsync();
            ShowAlert($"Could not open incoming magnet link: {ex.Message}");
        }
    }

    // ─── Alerts ──────────────────────────────────────────────────────────────

    private void ShowAlert(string message, TorrentResult? fallbackItem = null)
    {
        AlertBannerText.Text = message;
        _lastNonStreamableItem = fallbackItem;
        AlertDownloadFallbackBtn.Visibility = fallbackItem != null ? Visibility.Visible : Visibility.Collapsed;
        AlertBanner.Visibility = Visibility.Visible;
    }

    private void HideAlert()
    {
        _lastNonStreamableItem = null;
        AlertBanner.Visibility = Visibility.Collapsed;
    }

    private void AlertDismiss_Click(object sender, RoutedEventArgs e) => HideAlert();

    private async void AlertDownloadFallbackBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = _lastNonStreamableItem;
        HideAlert();
        if (item == null) return;
        try
        {
            var magnet = await ResolveMagnetForItemAsync(item);
            if (!string.IsNullOrWhiteSpace(magnet))
            {
                await _torrentEngine.StartDownloadAsync(magnet, item.Title, _settings.DownloadDirectory);
                SwitchToTab(true);
            }
        }
        catch (Exception ex)
        {
            ShowAlert($"Could not start download: {ex.Message}");
        }
    }
}
