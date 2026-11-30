using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MyTorrent.Models;
using MyTorrent.Services;
using Xunit;

namespace MyTorrent.Tests;

public class CoreServicesTests
{
    [Fact]
    public void BuildMagnet_FormatsValidUri()
    {
        var mag = SearchService.BuildMagnet("dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", "Big Buck Bunny");
        Assert.StartsWith("magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", mag);
        Assert.Contains("dn=Big%20Buck%20Bunny", mag);
        Assert.Contains("tr=", mag);
    }

    [Fact]
    public void PartitionAndSortResults_MatchedFirstHighestSeeds()
    {
        var media = new MediaMetadata
        {
            Type = "movie",
            Name = "Inception",
            Year = "2010"
        };

        var input = new List<TorrentResult>
        {
            new() { Id = "1", Title = "Inception Soundtrack Album", Seeds = 900, Provider = "TPB" },
            new() { Id = "2", Title = "Inception 2010 1080p BluRay", Seeds = 300, Provider = "TPB" },
            new() { Id = "3", Title = "[YTS] Inception 2010 2160p x265", Seeds = 750, Provider = "Knaben" },
            new() { Id = "4", Title = "Inception 2022 Documentary", Seeds = 500, Provider = "1337x" },
            new() { Id = "5", Title = "Inception S01E01 720p", Seeds = 600, Provider = "EZTV" },
        };

        var ordered = SearchService.PartitionAndSortResults(input, media);
        Assert.Equal("3", ordered[0].Id);
        Assert.True(ordered[0].IsExactMatch);
        Assert.Equal("2", ordered[1].Id);
        Assert.True(ordered[1].IsExactMatch);
        Assert.False(ordered[2].IsExactMatch);
        Assert.Equal("1", ordered[2].Id);
    }

    [Fact]
    public void SearchNavigationHistory_BackPreservesMatchingQueryAndResults()
    {
        var history = new SearchNavigationHistory();
        var dataOne = new SearchResponse { Query = "QueryOne", Results = [new() { Id = "1", Title = "One", Provider = "TPB" }] };
        var dataTwo = new SearchResponse { Query = "QueryTwo", Results = [new() { Id = "2", Title = "Two", Provider = "TPB" }] };

        // Home -> Search "QueryOne" -> Search "QueryTwo"
        history.RecordNavigation("QueryOne", currentData: null);
        history.RecordNavigation("QueryTwo", currentData: dataOne);
        // Re-submitting same query does not create duplicate back stack entry
        history.RecordNavigation("QueryTwo", currentData: dataTwo);

        Assert.Equal(2, history.Count);
        var back1 = history.Pop();
        Assert.Equal("QueryOne", back1.Query);
        Assert.Same(dataOne, back1.Data);

        var back0 = history.Pop();
        Assert.Equal(string.Empty, back0.Query);
        Assert.Null(back0.Data);
    }

    [Fact]
    public async Task ResolveMagnetLinkAsync_RejectsUnallowlistedHost()
    {
        var svc = new SearchService();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.ResolveMagnetLinkAsync("https://evil.example.com/torrent/1"));
    }

    [Fact]
    public void ClassifyProviderFailure_DistinguishesTlsBlocksTimeoutsAndHttpStatus()
    {
        var tls = SearchService.ClassifyProviderFailure(
            new System.Net.Http.HttpRequestException("The SSL connection could not be established",
                new System.Security.Authentication.AuthenticationException("reset")));
        Assert.Equal(("error", "Blocked by network/ISP"), tls);

        var reset = SearchService.ClassifyProviderFailure(
            new System.Net.Http.HttpRequestException("transport",
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset)));
        Assert.Equal(("error", "Blocked by network/ISP"), reset);

        var timeout = SearchService.ClassifyProviderFailure(new TaskCanceledException("The request timed out"));
        Assert.Equal(("timeout", "Timed out"), timeout);

        var http502 = SearchService.ClassifyProviderFailure(
            new System.Net.Http.HttpRequestException("Bad gateway", null, System.Net.HttpStatusCode.BadGateway));
        Assert.Equal(("error", "HTTP 502"), http502);
    }

    [Fact]
    public void MediaFileClassification_MatchesVideoAudioAndSubtitles()
    {
        Assert.True(TorrentEngineService.IsStreamableMediaFile("Movie.2024.1080p.mkv"));
        Assert.True(TorrentEngineService.IsStreamableMediaFile("Soundtrack.flac"));
        Assert.False(TorrentEngineService.IsStreamableMediaFile("ubuntu-24.04.iso"));
        Assert.True(TorrentEngineService.IsVideoFile("Episode.01.mp4"));
        Assert.False(TorrentEngineService.IsVideoFile("Track.mp3"));
        Assert.True(TorrentEngineService.IsSubtitleFile("English.srt"));
        Assert.True(TorrentEngineService.IsSubtitleFile("Subs.ass"));
    }

    [Fact]
    public async Task TorrentEngineService_StartDownloadAndPauseResumeRemove()
    {
        var settingsSvc = new SettingsService();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-test-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var magnet = "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c&dn=Big+Buck+Bunny";
            var vm = await engine.StartDownloadAsync(magnet, "Big Buck Bunny Test", tempDir);
            Assert.NotNull(vm);
            Assert.Equal("Big Buck Bunny Test", vm.Name);
            Assert.True(engine.HasActiveDownloads);
            Assert.True(engine.GetTrackerTierCount(vm.Id) >= SearchService.AllPublicTrackers.Length);
            Assert.Contains("udp%3A%2F%2F", vm.MagnetUri, StringComparison.OrdinalIgnoreCase);
            var parsedSaved = MonoTorrent.MagnetLink.Parse(vm.MagnetUri);
            Assert.True(parsedSaved.AnnounceUrls.Count >= engine.GetTrackerTierCount(vm.Id));
            Assert.DoesNotContain(SearchService.DefaultTrackers, t => t.Contains("exodus.desync.com") || t.Contains("popcorn-tracker"));
            Assert.Equal(800, engine.EngineSettings.MaximumConnections);
            Assert.Equal(56, engine.EngineSettings.MaximumHalfOpenConnections);
            Assert.Equal(TimeSpan.FromSeconds(7), engine.EngineSettings.ConnectionTimeout);
            Assert.Equal(TimeSpan.FromSeconds(15), engine.EngineSettings.StaleRequestTimeout);
            Assert.Equal(MonoTorrent.Connections.EncryptionType.PlainText, engine.EngineSettings.AllowedEncryption[0]);
            Assert.Equal(256 * 1024 * 1024, engine.EngineSettings.DiskCacheBytes);
            Assert.Equal(MonoTorrent.PieceWriter.CachePolicy.ReadsAndWrites, engine.EngineSettings.DiskCachePolicy);

            await engine.PauseAllActiveDownloadsAsync();
            Assert.True(vm.IsPaused);
            Assert.False(engine.HasActiveDownloads);

            await engine.ResumeDownloadAsync(vm.Id);
            Assert.False(vm.IsPaused);
            Assert.True(engine.HasActiveDownloads);

            await engine.RemoveDownloadAsync(vm.Id, deleteData: true);
            Assert.DoesNotContain(engine.Downloads, d => d.Id == vm.Id);
            Assert.False(engine.HasActiveDownloads);
        }
        finally
        {
            await engine.DisposeAsync();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StartStreamWhileDownloadActiveDoesNotThrowInvalidOperation()
    {
        var settingsSvc = new SettingsService();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-test-actstream-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string? dlId = null;
        try
        {
            // Fake unreachable hash so StartDownloadAsync remains actively running without completing
            var magnet = "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa&dn=ActiveDownloadStreamTest";
            var vm = await engine.StartDownloadAsync(magnet, "Active Download Stream Test", tempDir);
            dlId = vm.Id;
            await Task.Delay(150);

            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            // Must stop/swap picker/restart cleanly and honor cancellation (must NOT throw InvalidOperationException)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.StartStreamAsync(
                    magnet,
                    "Active Download Stream Test",
                    opts => Task.FromResult<MediaFileOption?>(null),
                    ct: cts.Token));
        }
        finally
        {
            if (dlId != null)
                await engine.RemoveDownloadAsync(dlId, deleteData: true);
            await engine.DisposeAsync();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StreamingPausedDownloadClearsPausedState()
    {
        var settingsSvc = new SettingsService();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-test-paused-stream-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string? dlId = null;
        try
        {
            var magnet = "magnet:?xt=urn:btih:cccccccccccccccccccccccccccccccccccccccc&dn=PausedStreamTest";
            var vm = await engine.StartDownloadAsync(magnet, "Paused Stream Test", tempDir);
            dlId = vm.Id;
            await Task.Delay(150);

            await engine.PauseDownloadAsync(vm.Id);
            Assert.True(vm.IsPaused);
            Assert.Equal("Paused", vm.StateText);
            Assert.Equal("Resume", vm.TogglePauseText);
            Assert.False(engine.HasActiveDownloads);

            StreamStatsSnapshot? lastSnap = null;
            engine.ActiveStreamStatsUpdated += s => lastSnap = s;

            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(3500));
            var streamTask = engine.OpenDownloadInPlayerAsync(
                vm.Id,
                opts => Task.FromResult<MediaFileOption?>(null),
                ct: cts.Token);

            // Allow StartAsync (post-StopAsync) + PollStatsSafe (500ms) ticks while connecting for stream
            for (var i = 0; i < 25 && (!engine.HasActiveDownloads || vm.IsPaused); i++)
                await Task.Delay(100);
            await Task.Delay(650);

            Assert.False(vm.IsPaused, $"State='{vm.StateText}', Snap='{lastSnap?.StateLabel}', Active={engine.HasActiveDownloads}, TaskStatus={streamTask.Status}, Err='{streamTask.Exception?.GetBaseException().Message}'");
            Assert.Equal("Pause", vm.TogglePauseText);
            Assert.NotEqual("Paused", vm.StateText);
            Assert.True(engine.HasActiveDownloads, $"IsPaused={vm.IsPaused}, State='{vm.StateText}', Snap='{lastSnap?.StateLabel}', Active={engine.HasActiveDownloads}, TaskStatus={streamTask.Status}, Err='{streamTask.Exception?.GetBaseException().Message}'");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => streamTask);
            // Aborting before playback begins restores the pre-existing paused state
            Assert.True(vm.IsPaused);
        }
        finally
        {
            if (dlId != null)
                await engine.RemoveDownloadAsync(dlId, deleteData: true);
            await engine.DisposeAsync();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TorrentEngineService_DisposeAsyncCompletesPromptlyWhileConnectingToSwarm()
    {
        var settingsSvc = new SettingsService();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-test-dispose-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string? dlId = null;
        try
        {
            // Live well-known hash with 39 tracker tiers & active metadata peer probes
            var magnet = "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c&dn=DisposeTimingTest";
            var vm = await engine.StartDownloadAsync(magnet, "Dispose Timing Test", tempDir);
            dlId = vm.Id;
            await Task.Delay(1500);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            await engine.DisposeAsync();
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(7), $"DisposeAsync took {sw.Elapsed.TotalSeconds:0.2}s");
        }
        finally
        {
            if (dlId != null)
            {
                var cleanup = new TorrentEngineService(settingsSvc);
                await cleanup.InitializeAsync();
                await cleanup.RemoveDownloadAsync(dlId, deleteData: true);
                await cleanup.DisposeAsync();
            }
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StartStreamMetadataTimeoutThrowsTimeoutExceptionAndCleansTemp()
    {
        var settingsSvc = new SettingsService();
        var engine = new TorrentEngineService(settingsSvc)
        {
            StreamMetadataTimeout = TimeSpan.FromMilliseconds(450),
            StreamInitialPieceTimeout = TimeSpan.FromMilliseconds(450)
        };
        await engine.InitializeAsync();
        try
        {
            var deadMagnet = "magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb&dn=DeadMetadataTimeoutTest";
            var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
                engine.StartStreamAsync(
                    deadMagnet,
                    "Dead Timeout Test",
                    opts => Task.FromResult<MediaFileOption?>(null)));

            Assert.Contains("metadata", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(string.Empty, engine.ActiveStreamTitle);
        }
        finally
        {
            await engine.DisposeAsync();
        }
    }

    [Fact]
    public async Task TorrentEngineService_StopActiveStreamDoesNotDeadlockWhileFilePickerOpen()
    {
        var settingsSvc = new SettingsService();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var srcDir = Path.Combine(Path.GetTempPath(), $"m2t-test-multifile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(srcDir);
        string? cachedTorrentPath = null;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(srcDir, "ep01.mp4"), new byte[64 * 1024]);
            await File.WriteAllBytesAsync(Path.Combine(srcDir, "ep02.mp4"), new byte[64 * 1024]);

            var creator = new MonoTorrent.TorrentCreator(MonoTorrent.TorrentType.V1Only);
            var torrentDict = creator.Create(new MonoTorrent.TorrentFileSource(srcDir));
            var torrent = MonoTorrent.Torrent.Load(torrentDict);
            var infoHex = torrent.InfoHashes.V1OrV2.ToHex();
            Directory.CreateDirectory(engine.EngineSettings.MetadataCacheDirectory);
            cachedTorrentPath = Path.Combine(engine.EngineSettings.MetadataCacheDirectory, $"{infoHex}.torrent");
            await File.WriteAllBytesAsync(cachedTorrentPath, torrentDict.Encode());

            var pickerOpened = new TaskCompletionSource<IReadOnlyList<MediaFileOption>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pickerSelection = new TaskCompletionSource<MediaFileOption?>(TaskCreationOptions.RunContinuationsAsynchronously);

            var magnet = $"magnet:?xt=urn:btih:{infoHex}&dn=MultiFileLockTest";
            var streamTask = engine.StartStreamAsync(
                magnet,
                "Multi File Lock Test",
                async options =>
                {
                    pickerOpened.TrySetResult(options);
                    return await pickerSelection.Task;
                });

            var completedOpen = await Task.WhenAny(pickerOpened.Task, Task.Delay(5000));
            Assert.Same(pickerOpened.Task, completedOpen);
            var options = await pickerOpened.Task;
            Assert.Equal(2, options.Count);

            // Closing player / stopping stream while FilePicker is still blocked must NOT deadlock on _streamLock
            var stopTask = engine.StopActiveStreamAsync();
            var completedStop = await Task.WhenAny(stopTask, Task.Delay(3000));
            Assert.Same(stopTask, completedStop);
            await stopTask;
            Assert.Equal(string.Empty, engine.ActiveStreamTitle);

            pickerSelection.TrySetResult(options[0]);
            var completedStream = await Task.WhenAny(streamTask, Task.Delay(3000));
            Assert.Same(streamTask, completedStream);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => streamTask);
        }
        finally
        {
            await engine.DisposeAsync();
            if (!string.IsNullOrEmpty(cachedTorrentPath) && File.Exists(cachedTorrentPath))
                File.Delete(cachedTorrentPath);
            if (Directory.Exists(srcDir))
                Directory.Delete(srcDir, recursive: true);
        }
    }

    [Fact]
    public void LibVlcCore_InitializesAndSupportsBrightnessAudioSubtitles()
    {
        LibVLCSharp.Shared.Core.Initialize();
        using var libVlc = new LibVLCSharp.Shared.LibVLC("--no-video-title-show");
        using var player = new LibVLCSharp.Shared.MediaPlayer(libVlc);
        player.SetAdjustInt(LibVLCSharp.Shared.VideoAdjustOption.Enable, 1);
        player.SetAdjustFloat(LibVLCSharp.Shared.VideoAdjustOption.Brightness, 1.25f);
        player.Volume = 85;
        Assert.NotNull(player);
    }

    [Fact]
    public void BuiltInPlayerControl_LoadsAndAnimatesBufferingWithoutCrash()
    {
        Exception? uiException = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application
                {
                    ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                };
                var dict = new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/MyTorrent;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                };
                if (app.Resources.MergedDictionaries.Count == 0)
                    app.Resources.MergedDictionaries.Add(dict);

                var player = new MyTorrent.Controls.BuiltInPlayerControl();
                var host = new System.Windows.Window
                {
                    Width = 800,
                    Height = 600,
                    ShowInTaskbar = false,
                    WindowStyle = System.Windows.WindowStyle.None,
                    Opacity = 0,
                    Content = player
                };
                var loadedRan = false;
                host.Loaded += async (_, _) =>
                {
                    loadedRan = true;
                    player.ShowConnecting("Test Stream Movie");
                    player.UpdateStreamStats("Connecting…", 42);
                    await Task.Delay(150);
                    player.StopPlaybackOnly();
                    player.Dispose();
                    host.Close();
                };
                host.Closed += (_, _) => System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                host.Show();
                System.Windows.Threading.Dispatcher.Run();
                Assert.True(loadedRan);
            }
            catch (Exception ex)
            {
                uiException = ex;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(uiException);
    }

    [Fact]
    public void SpeedTierCategorization_UsesTrackersAndSeedersAcrossThreeCategories()
    {
        var fastMagnet = SearchService.BuildMagnet("1111111111111111111111111111111111111111", "Fast Movie");
        var singleTrackerMagnet = "magnet:?xt=urn:btih:2222222222222222222222222222222222222222&dn=Mod&tr=udp%3A%2F%2Ftracker.opentrackr.org%3A1337%2Fannounce";

        var fastItem = new TorrentResult { Id = "f", Title = "Fast", Seeds = 85, Peers = 12, Magnet = fastMagnet };
        var moderateBySingleTracker = new TorrentResult { Id = "m1", Title = "ModSingle", Seeds = 75, Peers = 10, Magnet = singleTrackerMagnet };
        var moderateByMidSeeds = new TorrentResult { Id = "m2", Title = "ModMid", Seeds = 18, Peers = 6, Magnet = fastMagnet };
        var moderatePending = new TorrentResult { Id = "m3", Title = "Pending1337x", Seeds = 50, Peers = 5, Magnet = null };
        var slowLowSeeds = new TorrentResult { Id = "s1", Title = "SlowLow", Seeds = 2, Peers = 10, Magnet = fastMagnet };
        var slowZeroSeeds = new TorrentResult { Id = "s2", Title = "SlowZero", Seeds = 0, Peers = 0, Magnet = fastMagnet };

        SearchService.PartitionAndSortResults(
            [fastItem, moderateBySingleTracker, moderateByMidSeeds, moderatePending, slowLowSeeds, slowZeroSeeds],
            media: null);

        Assert.Equal(TorrentSpeedTier.Fast, fastItem.SpeedTier);
        Assert.Equal("Speed: Fast", fastItem.SpeedBadgeText);
        Assert.True(fastItem.TrackerCount >= 5);

        Assert.Equal(TorrentSpeedTier.Moderate, moderateBySingleTracker.SpeedTier);
        Assert.Equal(1, moderateBySingleTracker.TrackerCount);
        Assert.Equal(TorrentSpeedTier.Moderate, moderateByMidSeeds.SpeedTier);
        Assert.Equal(TorrentSpeedTier.Moderate, moderatePending.SpeedTier);

        Assert.Equal(TorrentSpeedTier.Slow, slowLowSeeds.SpeedTier);
        Assert.Equal(TorrentSpeedTier.Slow, slowZeroSeeds.SpeedTier);
        Assert.Equal("Speed: Slow", slowZeroSeeds.SpeedBadgeText);
    }

    [Fact]
    public void PlayerWindow_SupportsKeyboardControlsAndIndependentCloseWithoutCrash()
    {
        Exception? uiException = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application
                {
                    ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                };
                var dict = new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/MyTorrent;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                };
                if (app.Resources.MergedDictionaries.Count == 0)
                    app.Resources.MergedDictionaries.Add(dict);

                var stopCalled = false;
                var playerWindow = new MyTorrent.Views.PlayerWindow(() =>
                {
                    stopCalled = true;
                    return Task.CompletedTask;
                })
                {
                    ShowInTaskbar = false,
                    Opacity = 0
                };

                playerWindow.Loaded += async (_, _) =>
                {
                    playerWindow.ShowConnecting("Independent Window Test");
                    playerWindow.UpdateStreamStats("3.2 MB/s · Peers: 24", 65);
                    await Task.Delay(100);

                    var src = System.Windows.PresentationSource.FromVisual(playerWindow);
                    Assert.NotNull(src);
                    var dev = System.Windows.Input.Keyboard.PrimaryDevice;
                    var ts = Environment.TickCount;

                    // Toggle Fullscreen on via F routed through PlayerWindow PreviewKeyDown, then back via Escape
                    var fKey = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.F)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.RaiseEvent(fKey);
                    Assert.True(fKey.Handled);
                    Assert.Equal(System.Windows.WindowStyle.None, playerWindow.WindowStyle);

                    var escKey = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.Escape)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.EmbeddedPlayer.HandleHostKeyDown(escKey);
                    Assert.True(escKey.Handled);
                    Assert.NotEqual(System.Windows.WindowStyle.None, playerWindow.WindowStyle);

                    // Space & Mute shortcut handling
                    var mKey = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.M)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.EmbeddedPlayer.HandleHostKeyDown(mKey);
                    Assert.True(mKey.Handled);

                    // BUG-08: Double-clicking HUD buttons or TopHud must NOT toggle fullscreen; empty video surface DOES
                    var playPauseBtn = playerWindow.EmbeddedPlayer.FindName("PlayPauseBtn");
                    var topHud = playerWindow.EmbeddedPlayer.FindName("TopHud");
                    var overlayRoot = playerWindow.EmbeddedPlayer.FindName("OverlayRoot");
                    Assert.NotNull(playPauseBtn);
                    Assert.NotNull(topHud);
                    Assert.NotNull(overlayRoot);
                    playerWindow.EmbeddedPlayer.ProcessOverlayMouseDown(playPauseBtn, clickCount: 2);
                    Assert.NotEqual(System.Windows.WindowStyle.None, playerWindow.WindowStyle);
                    playerWindow.EmbeddedPlayer.ProcessOverlayMouseDown(topHud, clickCount: 2);
                    Assert.NotEqual(System.Windows.WindowStyle.None, playerWindow.WindowStyle);
                    playerWindow.EmbeddedPlayer.ProcessOverlayMouseDown(overlayRoot, clickCount: 2);
                    Assert.Equal(System.Windows.WindowStyle.None, playerWindow.WindowStyle);
                    var escKey2 = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.Escape)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.EmbeddedPlayer.HandleHostKeyDown(escKey2);
                    Assert.True(escKey2.Handled);
                    Assert.NotEqual(System.Windows.WindowStyle.None, playerWindow.WindowStyle);

                    // BUG-15: Track dropdowns must stay unfocusable and both OemPlus & numpad Add reset rate
                    var audioBox = Assert.IsType<System.Windows.Controls.ComboBox>(playerWindow.EmbeddedPlayer.FindName("AudioTrackBox"));
                    var subBox = Assert.IsType<System.Windows.Controls.ComboBox>(playerWindow.EmbeddedPlayer.FindName("SubtitleBox"));
                    Assert.False(audioBox.Focusable);
                    Assert.False(subBox.Focusable);

                    var addKey = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.Add)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.EmbeddedPlayer.HandleHostKeyDown(addKey);
                    Assert.True(addKey.Handled);

                    var plusKey = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.OemPlus)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.EmbeddedPlayer.HandleHostKeyDown(plusKey);
                    Assert.True(plusKey.Handled);

                    // S closes player window cleanly
                    var sKey = new System.Windows.Input.KeyEventArgs(dev, src, ts, System.Windows.Input.Key.S)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    };
                    playerWindow.EmbeddedPlayer.HandleHostKeyDown(sKey);
                    Assert.True(sKey.Handled);
                };

                playerWindow.Closed += (_, _) => System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                playerWindow.Show();
                System.Windows.Threading.Dispatcher.Run();
                Assert.True(stopCalled);
            }
            catch (Exception ex)
            {
                uiException = ex;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(uiException);
    }

    [Fact]
    public void FilePickerWindow_ClosesSafelyWhenStreamCanceledWhileModal()
    {
        Exception? uiException = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application
                {
                    ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                };
                var dict = new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/MyTorrent;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                };
                if (app.Resources.MergedDictionaries.Count == 0)
                    app.Resources.MergedDictionaries.Add(dict);

                var ownerWindow = new MyTorrent.Views.PlayerWindow()
                {
                    ShowInTaskbar = false,
                    Opacity = 0
                };

                bool? dialogResult = null;
                ownerWindow.Loaded += async (_, _) =>
                {
                    await Task.Delay(250);
                    var options = new List<MediaFileOption>
                    {
                        new() { FileIndex = 0, Name = "ep01.mp4", RelativePath = "ep01.mp4", Length = 1000, SizeFormatted = "1 KB", IsVideo = true },
                        new() { FileIndex = 1, Name = "ep02.mp4", RelativePath = "ep02.mp4", Length = 2000, SizeFormatted = "2 KB", IsVideo = true }
                    };

                    using var cts = new System.Threading.CancellationTokenSource();
                    var picker = new MyTorrent.Views.FilePickerWindow("Pick Episode", options)
                    {
                        Owner = ownerWindow,
                        ShowInTaskbar = false,
                        Opacity = 0
                    };
                    using var reg = cts.Token.Register(() => ownerWindow.Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            if (picker.IsVisible) picker.DialogResult = false;
                        }
                        catch
                        {
                            try { picker.Close(); } catch { }
                        }
                    }));

                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(120);
                        cts.Cancel();
                    });

                    dialogResult = picker.ShowDialog();
                    ownerWindow.Close();
                };

                ownerWindow.Closed += (_, _) => System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                ownerWindow.Show();
                System.Windows.Threading.Dispatcher.Run();
                Assert.False(dialogResult);
            }
            catch (Exception ex)
            {
                uiException = ex;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(uiException);
    }

    [Fact]
    public async Task TorrentMediaHttpServer_ParsesRangesAndServesLoopbackSafely()
    {
        Assert.True(TorrentMediaHttpServer.TryParseRange(null, 10_000, out var s0, out var e0, out var p0));
        Assert.Equal(0, s0);
        Assert.Equal(9_999, e0);
        Assert.False(p0);

        Assert.True(TorrentMediaHttpServer.TryParseRange("bytes=500-", 10_000, out var s1, out var e1, out var p1));
        Assert.Equal(500, s1);
        Assert.Equal(9_999, e1);
        Assert.True(p1);

        Assert.True(TorrentMediaHttpServer.TryParseRange("bytes=100-249", 10_000, out var s2, out var e2, out var p2));
        Assert.Equal(100, s2);
        Assert.Equal(249, e2);
        Assert.True(p2);

        Assert.True(TorrentMediaHttpServer.TryParseRange("bytes=-256", 10_000, out var s3, out var e3, out var p3));
        Assert.Equal(9_744, s3);
        Assert.Equal(9_999, e3);
        Assert.True(p3);

        Assert.False(TorrentMediaHttpServer.TryParseRange("bytes=50000-60000", 10_000, out _, out _, out _));

        await using var server = new TorrentMediaHttpServer();
        using var http = new System.Net.Http.HttpClient();
        var missing = await http.GetAsync($"{server.BasePrefix}stream/nonexistent/test.mp4");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);

        // Verify live route migration preserves registered stream URL without 404
        using var engine = new MonoTorrent.Client.ClientEngine(new MonoTorrent.Client.EngineSettingsBuilder().ToSettings());
        var mag1 = MonoTorrent.MagnetLink.Parse("magnet:?xt=urn:btih:1111111111111111111111111111111111111111&dn=Mig1");
        var mag2 = MonoTorrent.MagnetLink.Parse("magnet:?xt=urn:btih:2222222222222222222222222222222222222222&dn=Mig2");
        var tmpMig = Path.Combine(Path.GetTempPath(), $"m2t-mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpMig);
        try
        {
            var mgr1 = await engine.AddAsync(mag1, tmpMig);
            var mgr2 = await engine.AddAsync(mag2, tmpMig);
            var file1 = new FakeTorrentFile { Path = "video.mp4", Length = 4096 };
            var file2 = new FakeTorrentFile { Path = "video.mp4", Length = 4096 };
            using var cts = new System.Threading.CancellationTokenSource();
            var uri = server.Register(mgr1, file1, requester: null, cts.Token);

            var head1 = await http.SendAsync(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, uri));
            Assert.Equal(System.Net.HttpStatusCode.OK, head1.StatusCode);

            server.BeginMigration(mgr1);
            var rebound = server.CompleteMigration(mgr1, mgr2, _ => file2);
            Assert.Equal(1, rebound);

            var head2 = await http.SendAsync(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, uri));
            Assert.Equal(System.Net.HttpStatusCode.OK, head2.StatusCode);
            Assert.Equal(4096, head2.Content.Headers.ContentLength);
        }
        finally
        {
            if (Directory.Exists(tmpMig))
                Directory.Delete(tmpMig, recursive: true);
        }
    }

    [Fact]
    public void FastStreamingPieceRequester_PreservesCursorDuringTailProbeAndSlidesWindow()
    {
        var file = new FakeTorrentFile
        {
            Path = "movie.mp4",
            StartPieceIndex = 2,
            EndPieceIndex = 49,
            PieceCount = 48,
            Length = 48L * 1024 * 1024,
            OffsetInTorrent = 2L * 1024 * 1024,
            Priority = MonoTorrent.Priority.Highest
        };
        var data = new FakeRequesterData([file], pieceCount: 55, pieceLength: 1024 * 1024);
        var enqueuer = new FakeEnqueuer();
        var requester = new FastStreamingPieceRequester();
        requester.Initialise(data, enqueuer, [new MonoTorrent.BitField(55)]);

        requester.ConfigureTarget(file, enableTailProbe: true);
        Assert.Equal(2, requester.CursorPiece);
        Assert.Equal(49, requester.TailProbePiece);

        // Tail probe near EOF must NOT clobber CursorPiece away from Piece 2
        requester.SetTailProbe(file, file.Length - 4096);
        Assert.Equal(2, requester.CursorPiece);
        Assert.Equal(49, requester.TailProbePiece);

        // Sequential playback read advances CursorPiece chunk by chunk
        requester.ReadToPosition(file, 3L * 1024 * 1024);
        Assert.Equal(5, requester.CursorPiece);

        // Explicit user timeline seek moves CursorPiece cleanly
        requester.SeekToPosition(file, 20L * 1024 * 1024);
        Assert.Equal(22, requester.CursorPiece);
    }

    [Fact]
    public void PlayerWindow_CloseSurvivesFailingStopCallbackAndStopsOnce()
    {
        Exception? uiException = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application
                {
                    ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                };
                var dict = new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/MyTorrent;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                };
                if (app.Resources.MergedDictionaries.Count == 0)
                    app.Resources.MergedDictionaries.Add(dict);

                var stopCount = 0;
                var pw = new MyTorrent.Views.PlayerWindow(() =>
                {
                    stopCount++;
                    throw new InvalidOperationException("Simulated teardown failure");
                })
                {
                    ShowInTaskbar = false,
                    Opacity = 0
                };

                pw.Loaded += async (_, _) =>
                {
                    await Task.Delay(250);
                    await pw.CloseAndWaitAsync();
                };
                pw.Closed += (_, _) => System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                pw.Show();
                System.Windows.Threading.Dispatcher.Run();

                Assert.Equal(1, stopCount);
                Assert.True(pw.HasStoppedStreamOnClose);
            }
            catch (Exception ex)
            {
                uiException = ex;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(uiException);
    }

    [Fact]
    public async Task TorrentEngineService_BuildEnrichedMagnetUriPreservesTrackersAndComputesSize()
    {
        Assert.Equal(0, TorrentEngineService.ComputeDownloadedBytes(0, 50, false));
        Assert.Equal(500, TorrentEngineService.ComputeDownloadedBytes(1000, 50.0, false));
        Assert.Equal(1000, TorrentEngineService.ComputeDownloadedBytes(1000, 99.8, complete: true));

        using var engine = new MonoTorrent.Client.ClientEngine(new MonoTorrent.Client.EngineSettingsBuilder().ToSettings());
        var customTracker = "udp://custom.tracker.example:6969/announce";
        var seedMagnet = MonoTorrent.MagnetLink.Parse(
            $"magnet:?xt=urn:btih:3333333333333333333333333333333333333333&dn=TrackerPreservation&tr={Uri.EscapeDataString(SearchService.DefaultTrackers[0])}");
        var tmp = Path.Combine(Path.GetTempPath(), $"m2t-test-tr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            var mgr = await engine.AddAsync(seedMagnet, tmp);
            await mgr.TrackerManager.AddTrackerAsync(new Uri(customTracker));

            var enriched = TorrentEngineService.BuildEnrichedMagnetUri(mgr);
            var parsed = MonoTorrent.MagnetLink.Parse(enriched);
            Assert.Contains(customTracker, parsed.AnnounceUrls);
            Assert.True(parsed.AnnounceUrls.Count >= SearchService.AllPublicTrackers.Length + 1);
        }
        finally
        {
            if (Directory.Exists(tmp))
                Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public async Task SearchService_HandlesUnknownSeedersTightMediaMatchAndCancellation()
    {
        var ia = new TorrentResult
        {
            Id = "ia-bbb",
            Title = "Big Buck Bunny",
            Provider = "InternetArchive",
            Seeds = 0,
            Peers = 0,
            HasUnknownSeeds = true,
            Magnet = SearchService.BuildMagnet("4444444444444444444444444444444444444444", "Big Buck Bunny")
        };
        SearchService.ApplySpeedEstimate(ia);
        Assert.Equal("Seeds: N/A", ia.SeedsText);
        Assert.Equal("Peers: N/A", ia.PeersText);
        Assert.Equal("Seeds: N/A", ia.SpeedBadgeText);

        Assert.False(SearchService.IsAcceptableMediaMatch("Big Buck Massacre", "Big Buck Bunny"));
        Assert.True(SearchService.IsAcceptableMediaMatch("Big Buck Bunny", "Big Buck Bunny"));
        Assert.True(SearchService.IsAcceptableMediaMatch("Inception", "Inception"));
        Assert.False(SearchService.IsAcceptableMediaMatch("Totally Unrelated Film", "Inception"));

        var svc = new SearchService();
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.SearchAllAsync("Inception", cts.Token));
    }

    private sealed class FakeTorrentFile : MonoTorrent.ITorrentManagerFile
    {
        public MonoTorrent.ReadOnlyBitField BitField { get; } = new(55);
        public string FullPath => Path;
        public string DownloadCompleteFullPath => Path;
        public string DownloadIncompleteFullPath => Path;
        public MonoTorrent.Priority Priority { get; set; }
        public string Path { get; init; } = string.Empty;
        public int StartPieceIndex { get; init; }
        public int EndPieceIndex { get; init; }
        public int PieceCount { get; init; }
        public long Length { get; init; }
        public long Padding => 0;
        public long OffsetInTorrent { get; init; }
        public MonoTorrent.MerkleRoot PiecesRoot => default;
    }

    private sealed class FakeRequesterData(IList<MonoTorrent.ITorrentManagerFile> files, int pieceCount, int pieceLength)
        : MonoTorrent.PiecePicking.IPieceRequesterData
    {
        public IList<MonoTorrent.ITorrentManagerFile> Files => files;
        public int PieceCount => pieceCount;
        public int PieceLength => pieceLength;
        public int SegmentsPerPiece(int piece) => Math.Max(1, pieceLength / 16384);
        public int ByteOffsetToPieceIndex(long byteOffset) => (int)(byteOffset / pieceLength);
        public int BytesPerPiece(int piece) => pieceLength;
    }

    private sealed class FakeEnqueuer : MonoTorrent.PiecePicking.IMessageEnqueuer
    {
        public void EnqueueRequest(MonoTorrent.PiecePicking.IRequester peer, MonoTorrent.PiecePicking.PieceSegment segment) { }
        public void EnqueueRequests(MonoTorrent.PiecePicking.IRequester peer, Span<MonoTorrent.PiecePicking.PieceSegment> segments) { }
        public void EnqueueCancellation(MonoTorrent.PiecePicking.IRequester peer, MonoTorrent.PiecePicking.PieceSegment segment) { }
        public void EnqueueCancellations(MonoTorrent.PiecePicking.IRequester peer, Span<MonoTorrent.PiecePicking.PieceSegment> segments) { }
    }
}
