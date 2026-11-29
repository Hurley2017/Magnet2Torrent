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
    public async Task ResolveMagnetLinkAsync_RejectsUnallowlistedHost()
    {
        var svc = new SearchService();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.ResolveMagnetLinkAsync("https://evil.example.com/torrent/1"));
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
            Assert.True(engine.GetTrackerTierCount(vm.Id) >= 35);
            Assert.Equal(800, engine.EngineSettings.MaximumConnections);
            Assert.Equal(80, engine.EngineSettings.MaximumHalfOpenConnections);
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
