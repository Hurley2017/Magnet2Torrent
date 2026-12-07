using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using MyTorrent.Models;
using MyTorrent.Services;
using Xunit;

namespace MyTorrent.Tests;

[Collection("TorrentEngine")]
public class CoreServicesTests
{
    private static SettingsService CreateIsolatedSettings(out string tempAppData)
    {
        tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-appdata-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        return new SettingsService(tempAppData);
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    // ─── Ported Core Tests (from windows/MyTorrent.Tests/CoreServicesTests.cs) ───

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
    public void PartitionAndSortResults_ReturnsAllResultsWithoutCap()
    {
        var media = new MediaMetadata
        {
            Type = "movie",
            Name = "Inception",
            Year = "2010"
        };

        var input = new List<TorrentResult>();
        for (var i = 0; i < 150; i++)
        {
            var isMatch = i % 2 == 0;
            input.Add(new TorrentResult
            {
                Id = $"id-{i}",
                Title = isMatch
                    ? $"Inception 2010 1080p Release {i}"
                    : $"Inception Soundtrack Collection {i}",
                Seeds = 1000 - i,
                Provider = i % 3 == 0 ? "TPB" : i % 3 == 1 ? "Knaben" : "1337x"
            });
        }

        var ordered = SearchService.PartitionAndSortResults(input, media);
        Assert.Equal(150, ordered.Count);
        Assert.Equal(75, ordered.Count(r => r.IsExactMatch));
        Assert.True(ordered.Take(75).All(r => r.IsExactMatch));
        Assert.True(ordered.Skip(75).All(r => !r.IsExactMatch));

        var unannotated = SearchService.PartitionAndSortResults(input, media: null);
        Assert.Equal(150, unannotated.Count);
    }

    [Fact]
    public void ParseTorrentioStreamsJson_ReturnsAllStreamsWithout35Cap()
    {
        var streams = Enumerable.Range(0, 50).Select(i => new
        {
            infoHash = $"{i + 1:x40}",
            title = $"Big.Buck.Bunny.2008.1080p.Release.{i}\n👤 {100 - i} 💾 1.5 GB"
        });
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { streams }));

        var parsed = SearchService.ParseTorrentioStreamsJson(doc.RootElement);
        Assert.Equal(50, parsed.Count);
    }

    [Fact]
    public void SearchNavigationHistory_BackPreservesMatchingQueryAndResults()
    {
        var history = new SearchNavigationHistory();
        var dataOne = new SearchResponse { Query = "QueryOne", Results = [new() { Id = "1", Title = "One", Provider = "TPB" }] };
        var dataTwo = new SearchResponse { Query = "QueryTwo", Results = [new() { Id = "2", Title = "Two", Provider = "TPB" }] };

        history.RecordNavigation("QueryOne", currentData: null);
        history.RecordNavigation("QueryTwo", currentData: dataOne);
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
            new HttpRequestException("The SSL connection could not be established",
                new AuthenticationException("reset")));
        Assert.Equal(("error", "Blocked by network/ISP"), tls);

        var reset = SearchService.ClassifyProviderFailure(
            new HttpRequestException("transport",
                new SocketException((int)SocketError.ConnectionReset)));
        Assert.Equal(("error", "Blocked by network/ISP"), reset);

        var timeout = SearchService.ClassifyProviderFailure(new TaskCanceledException("The request timed out"));
        Assert.Equal(("timeout", "Timed out"), timeout);

        var http502 = SearchService.ClassifyProviderFailure(
            new HttpRequestException("Bad gateway", null, HttpStatusCode.BadGateway));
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
        var settingsSvc = CreateIsolatedSettings(out var appData);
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
            TryDeleteDir(tempDir);
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StartStreamWhileDownloadActiveDoesNotThrowInvalidOperation()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-test-actstream-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string? dlId = null;
        try
        {
            var magnet = "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa&dn=ActiveDownloadStreamTest";
            var vm = await engine.StartDownloadAsync(magnet, "Active Download Stream Test", tempDir);
            dlId = vm.Id;
            await Task.Delay(150);

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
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
            TryDeleteDir(tempDir);
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StreamingPausedDownloadClearsPausedState()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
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

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(3500));
            var streamTask = engine.OpenDownloadInPlayerAsync(
                vm.Id,
                opts => Task.FromResult<MediaFileOption?>(null),
                ct: cts.Token);

            for (var i = 0; i < 25 && (!engine.HasActiveDownloads || vm.IsPaused); i++)
                await Task.Delay(100);
            await Task.Delay(650);

            Assert.False(vm.IsPaused, $"State='{vm.StateText}', Snap='{lastSnap?.StateLabel}', Active={engine.HasActiveDownloads}");
            Assert.Equal("Pause", vm.TogglePauseText);
            Assert.NotEqual("Paused", vm.StateText);
            Assert.True(engine.HasActiveDownloads);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => streamTask);
            Assert.True(vm.IsPaused);
        }
        finally
        {
            if (dlId != null)
                await engine.RemoveDownloadAsync(dlId, deleteData: true);
            await engine.DisposeAsync();
            TryDeleteDir(tempDir);
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task TorrentEngineService_DisposeAsyncCompletesPromptlyWhileConnectingToSwarm()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-test-dispose-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var magnet = "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c&dn=DisposeTimingTest";
            _ = await engine.StartDownloadAsync(magnet, "Dispose Timing Test", tempDir);
            await Task.Delay(1200);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            await engine.DisposeAsync();
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(7), $"DisposeAsync took {sw.Elapsed.TotalSeconds:0.2}s");
        }
        finally
        {
            TryDeleteDir(tempDir);
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StartStreamMetadataTimeoutThrowsTimeoutExceptionAndCleansTemp()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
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
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task TorrentEngineService_StopActiveStreamDoesNotDeadlockWhileFilePickerOpen()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var srcDir = Path.Combine(Path.GetTempPath(), $"m2t-test-multifile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(srcDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(srcDir, "ep01.mp4"), new byte[64 * 1024]);
            await File.WriteAllBytesAsync(Path.Combine(srcDir, "ep02.mp4"), new byte[64 * 1024]);

            var creator = new MonoTorrent.TorrentCreator(MonoTorrent.TorrentType.V1Only);
            var torrentDict = creator.Create(new MonoTorrent.TorrentFileSource(srcDir));
            var torrent = MonoTorrent.Torrent.Load(torrentDict);
            var infoHex = torrent.InfoHashes.V1OrV2.ToHex();
            Directory.CreateDirectory(engine.EngineSettings.MetadataCacheDirectory);
            var cachedTorrentPath = Path.Combine(engine.EngineSettings.MetadataCacheDirectory, $"{infoHex}.torrent");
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
            TryDeleteDir(srcDir);
            TryDeleteDir(appData);
        }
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
        using var http = new HttpClient();
        var missing = await http.GetAsync($"{server.BasePrefix}stream/nonexistent/test.mp4");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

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
            using var cts = new CancellationTokenSource();
            var uri = server.Register(mgr1, file1, requester: null, cts.Token);

            var head1 = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, uri));
            Assert.Equal(HttpStatusCode.OK, head1.StatusCode);
            Assert.Equal("bytes", string.Join(",", head1.Headers.GetValues("Accept-Ranges")));

            // Invalid Range returns 416
            var badRangeReq = new HttpRequestMessage(HttpMethod.Get, uri);
            badRangeReq.Headers.TryAddWithoutValidation("Range", "bytes=9000-10000");
            var badRangeRes = await http.SendAsync(badRangeReq);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, badRangeRes.StatusCode);

            server.BeginMigration(mgr1);
            var rebound = server.CompleteMigration(mgr1, mgr2, _ => file2);
            Assert.Equal(1, rebound);

            var head2 = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, uri));
            Assert.Equal(HttpStatusCode.OK, head2.StatusCode);
            Assert.Equal(4096, head2.Content.Headers.ContentLength);
        }
        finally
        {
            TryDeleteDir(tmpMig);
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

        requester.SetTailProbe(file, file.Length - 4096);
        Assert.Equal(2, requester.CursorPiece);
        Assert.Equal(49, requester.TailProbePiece);

        requester.ReadToPosition(file, 3L * 1024 * 1024);
        Assert.Equal(5, requester.CursorPiece);

        requester.SeekToPosition(file, 20L * 1024 * 1024);
        Assert.Equal(22, requester.CursorPiece);
    }

    [Fact]
    public void FastStreamingPieceRequester_PreservesConfiguredTargetAcrossStartAsyncInitialise()
    {
        // Multi-episode torrent: Episode 2 starts at piece 200 (pieces 0..199 are Episode 1 / DoNotDownload)
        var episode2 = new FakeTorrentFile
        {
            Path = "Season 1/S01E02.mkv",
            StartPieceIndex = 200,
            EndPieceIndex = 399,
            PieceCount = 200,
            Length = 200L * 1024 * 1024,
            OffsetInTorrent = 200L * 1024 * 1024,
            Priority = MonoTorrent.Priority.Highest
        };
        var data = new FakeRequesterData([episode2], pieceCount: 500, pieceLength: 1024 * 1024);
        var enqueuer = new FakeEnqueuer();
        var requester = new FastStreamingPieceRequester();

        // StartStreamAsync configures target BEFORE StartAsync() invokes Initialise(...)
        requester.ConfigureTarget(episode2, enableTailProbe: false);
        requester.Initialise(data, enqueuer, [new MonoTorrent.BitField(500)]);

        Assert.Equal(200, requester.CursorPiece);
        Assert.Equal(-1, requester.TailProbePiece);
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
            TryDeleteDir(tmp);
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
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.SearchAllAsync("Inception", cts.Token));
    }

    // ─── New Phase 1 Tests: ProviderConfigManager, OTA, AngleSharp/JSON, .torrent, ETA, Range Buffering ───

    [Fact]
    public async Task ProviderConfigManager_LoadsBuiltInChecksUpdateWithoutOverwritingAndHotReloadsOnConfirm()
    {
        var appData = Path.Combine(Path.GetTempPath(), $"m2t-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(appData);
        try
        {
            var builtInJson = ProviderConfigManager.ReadEmbeddedProvidersJson();
            var mgr = new ProviderConfigManager(appData);
            var builtInVersion = mgr.ActiveVersion;
            var remoteJson = builtInJson.Replace($"\"version\": \"{builtInVersion}\"", "\"version\": \"1.9.0\"");

            var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(remoteJson, Encoding.UTF8, "application/json")
            });
            using var http = new HttpClient(handler);

            mgr = new ProviderConfigManager(appData, httpClient: http);
            Assert.Equal(builtInVersion, mgr.ActiveVersion);
            Assert.Equal(ProviderConfigSource.BuiltIn, mgr.ActiveSource);
            Assert.True(mgr.ActiveConfig.Providers.Count >= 9);

            ProviderUpdateInfo? notified = null;
            mgr.UpdateAvailable += info => notified = info;

            // Background check MUST NOT overwrite active config
            var update = await mgr.CheckForUpdateAsync("https://magnet2torrent-iota.vercel.app/providers.json");
            Assert.NotNull(update);
            Assert.NotNull(notified);
            Assert.Equal("1.9.0", update!.AvailableVersion);
            Assert.Equal(builtInVersion, mgr.ActiveVersion);
            Assert.Equal(ProviderConfigSource.BuiltIn, mgr.ActiveSource);
            Assert.False(File.Exists(mgr.CacheFilePath));

            // User clicks "Download Now" -> persists atomically and hot-reloads
            var reloadedCount = 0;
            mgr.ConfigReloaded += (_, _) => reloadedCount++;
            await mgr.DownloadAndApplyUpdateAsync(update);

            Assert.Equal("1.9.0", mgr.ActiveVersion);
            Assert.Equal(ProviderConfigSource.Downloaded, mgr.ActiveSource);
            Assert.Equal(1, reloadedCount);
            Assert.True(File.Exists(mgr.CacheFilePath));

            // Fresh instance on startup picks cached 1.9.0 over built-in
            var mgr2 = new ProviderConfigManager(appData, httpClient: http);
            Assert.Equal("1.9.0", mgr2.ActiveVersion);
            Assert.Equal(ProviderConfigSource.Downloaded, mgr2.ActiveSource);

            // Newer embedded build (e.g. 2.0.0) supersedes older downloaded cache (1.9.0)
            var newerEmbedded = builtInJson.Replace($"\"version\": \"{builtInVersion}\"", "\"version\": \"2.0.0\"");
            var mgr3 = new ProviderConfigManager(appData, httpClient: http, embeddedJsonOverride: newerEmbedded);
            Assert.Equal("2.0.0", mgr3.ActiveVersion);
            Assert.Equal(ProviderConfigSource.BuiltIn, mgr3.ActiveSource);

            // Reset to Built-In deletes cache and restores built-in config
            mgr2.ResetToBuiltIn();
            Assert.Equal(builtInVersion, mgr2.ActiveVersion);
            Assert.Equal(ProviderConfigSource.BuiltIn, mgr2.ActiveSource);
            Assert.False(File.Exists(mgr2.CacheFilePath));
        }
        finally
        {
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task ProviderConfigManager_RejectsNonHttpsPrivateHostBadSchemaAndInvalidRegex()
    {
        var appData = Path.Combine(Path.GetTempPath(), $"m2t-cfg-sec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(appData);
        try
        {
            var mgr = new ProviderConfigManager(appData);

            // Non-HTTPS URL rejected
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mgr.CheckForUpdateAsync("http://mytorrent.vercel.app/providers.json"));

            // Loopback / private host SSRF rejected
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mgr.CheckForUpdateAsync("https://127.0.0.1/providers.json"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mgr.CheckForUpdateAsync("https://localhost/providers.json"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mgr.CheckForUpdateAsync("https://192.168.1.10/providers.json"));

            var baseJson = ProviderConfigManager.ReadEmbeddedProvidersJson();

            // Unsupported schemaVersion rejected
            var badSchema = baseJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99");
            Assert.False(ProviderConfigManager.TryValidateConfigJson(badSchema, false, out _, out var err1));
            Assert.Contains("schemaVersion", err1, StringComparison.OrdinalIgnoreCase);

            // Invalid regex rejected
            var badRegex = baseJson.Replace("magnet:\\\\?xt=urn:btih:[A-Za-z0-9]{32,40}[^\\\"'\\\\s<>]*", "[unclosed(");
            Assert.False(ProviderConfigManager.TryValidateConfigJson(badRegex, false, out _, out var err2));
            Assert.Contains("regex", err2, StringComparison.OrdinalIgnoreCase);

            // Private host inside allowedMagnetHosts rejected
            var badHost = baseJson.Replace("\"1337x.to\"", "\"127.0.0.1\"");
            Assert.False(ProviderConfigManager.TryValidateConfigJson(badHost, false, out _, out var err3));
            Assert.Contains("host", err3, StringComparison.OrdinalIgnoreCase);

            // SemVer comparison
            Assert.True(ProviderConfigManager.CompareSemVer("1.2.0", "1.1.9") > 0);
            Assert.True(ProviderConfigManager.CompareSemVer("1.0.0", "1.0.0-beta.1") > 0);
            Assert.Equal(0, ProviderConfigManager.CompareSemVer("1.0.0", "v1.0.0"));
        }
        finally
        {
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task GenericProviderEngine_ScrapesJsonAndAngleSharpHtmlDeterministically()
    {
        var json = ProviderConfigManager.ReadEmbeddedProvidersJson();
        Assert.True(ProviderConfigManager.TryValidateConfigJson(json, false, out var cfg, out _) && cfg != null);

        // 1. JSON array provider (ThePirateBay)
        var tpbDef = cfg!.Providers.Single(p => p.Name == "ThePirateBay");
        using var tpbDoc = JsonDocument.Parse("""
        [
          { "id": "0", "name": "No results returned", "info_hash": "0000000000000000000000000000000000000000", "size": "0", "seeders": "0", "leechers": "0", "added": "0" },
          { "id": "42", "name": "Big Buck Bunny 1080p", "info_hash": "dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", "size": "1073741824", "seeders": "120", "leechers": "15", "added": "1700000000" }
        ]
        """);
        var tpbResults = SearchService.ParseJsonProviderDocument(tpbDef, tpbDoc.RootElement, cfg.DefaultTrackers);
        Assert.Single(tpbResults);
        Assert.Equal("Big Buck Bunny 1080p", tpbResults[0].Title);
        Assert.Equal(120, tpbResults[0].Seeds);
        Assert.Equal(1073741824, tpbResults[0].SizeBytes);
        Assert.StartsWith("magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", tpbResults[0].Magnet);

        // 2. JSON objectMap + expandArray provider (SubsPlease)
        var spDef = cfg.Providers.Single(p => p.Name == "SubsPlease");
        using var spDoc = JsonDocument.Parse("""
        {
          "Frieren - 01": {
            "release_date": "2024-01-15T12:00:00Z",
            "page": "frieren",
            "downloads": [
              { "res": "1080", "magnet": "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa&xl=1400000000" }
            ]
          }
        }
        """);
        var spResults = SearchService.ParseJsonProviderDocument(spDef, spDoc.RootElement, cfg.DefaultTrackers);
        Assert.Single(spResults);
        Assert.Equal("[SubsPlease] Frieren - 01 (1080p)", spResults[0].Title);
        Assert.Equal(1400000000, spResults[0].SizeBytes);
        Assert.True(spResults[0].HasUnknownSeeds);
        Assert.Equal("https://subsplease.org/shows/frieren", spResults[0].Desc);

        // 3. HTML provider with removeSelector (1337x)
        var x1337Def = cfg.Providers.Single(p => p.Name == "1337x");
        const string x1337Html = """
        <table><tbody>
          <tr>
            <td class="name"><a href="/sub/1"></a><a href="/torrent/99/Big-Buck-Bunny/">Big Buck Bunny 4K</a></td>
            <td class="seeds">88</td>
            <td class="leeches">12</td>
            <td class="coll-date">Jan. 1st '25</td>
            <td class="size">2.5 GB<span class="seeds">88</span></td>
          </tr>
        </tbody></table>
        """;
        var x1337Results = await SearchService.ParseHtmlProviderDocumentAsync(x1337Def, x1337Html, "https://www.1337x.to", cfg.DefaultTrackers);
        Assert.Single(x1337Results);
        Assert.Equal("Big Buck Bunny 4K", x1337Results[0].Title);
        Assert.Equal("2.5 GB", x1337Results[0].Size);
        Assert.Equal(88, x1337Results[0].Seeds);
        Assert.Equal("https://www.1337x.to/torrent/99/Big-Buck-Bunny/", x1337Results[0].Desc);

        // 4. HTML provider with eq(-1) (Nyaa)
        var nyaaDef = cfg.Providers.Single(p => p.Name == "Nyaa");
        const string nyaaHtml = """
        <table class="torrent-list"><tbody>
          <tr>
            <td>Cat</td>
            <td><a class="comments" href="/view/1#comments">3</a><a href="/view/123">Sintel 1080p</a></td>
            <td><a href="magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb">M</a></td>
            <td>1.2 GiB</td>
            <td>2025-02-01 10:00</td>
            <td>45</td>
            <td>7</td>
          </tr>
        </tbody></table>
        """;
        var nyaaResults = await SearchService.ParseHtmlProviderDocumentAsync(nyaaDef, nyaaHtml, "https://nyaa.si", cfg.DefaultTrackers);
        Assert.Single(nyaaResults);
        Assert.Equal("Sintel 1080p", nyaaResults[0].Title);
        Assert.Equal("2025-02-01", nyaaResults[0].Time);
        Assert.Equal(45, nyaaResults[0].Seeds);
        Assert.Equal("https://nyaa.si/view/123", nyaaResults[0].Desc);

        // 5. Detail page magnet extraction via AngleSharp
        const string detailHtml = """
        <html><body><div class="infohash-box"><span>dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c</span></div></body></html>
        """;
        var resolved = await SearchService.ExtractMagnetFromDetailHtmlAsync(detailHtml, cfg, "Big Buck Bunny");
        Assert.StartsWith("magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", resolved);
    }

    [Fact]
    public async Task SearchService_ProgressiveStreamingStreamsCallbacksAndInvalidatesCacheOnReload()
    {
        var appData = Path.Combine(Path.GetTempPath(), $"m2t-prog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(appData);
        try
        {
            var requestCount = 0;
            var handler = new StubHttpHandler(req =>
            {
                Interlocked.Increment(ref requestCount);
                if (req.RequestUri!.Host.Contains("apibay.org"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        [{"id":"7","name":"Ubuntu 24.04 LTS ISO","info_hash":"dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c","size":"5000000000","seeders":"500","leechers":"20","added":"1710000000"}]
                        """, Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
            });

            using var http = new HttpClient(handler);
            var cfgMgr = new ProviderConfigManager(appData, httpClient: http);
            var svc = new SearchService(cfgMgr, httpClient: http);

            var callbacks = 0;
            var resp1 = await svc.SearchProgressiveAsync(
                "Ubuntu 24.04",
                onProviderCompleted: (stat, items) => Interlocked.Increment(ref callbacks));

            Assert.Equal(
                cfgMgr.ActiveConfig.Providers.Count(p => !string.Equals(p.Type, "stremio", StringComparison.OrdinalIgnoreCase)),
                callbacks);
            Assert.Contains(resp1.Results, r => r.Title == "Ubuntu 24.04 LTS ISO");
            var countAfterFirst = requestCount;

            // Second call hits bounded TTL cache (zero new HTTP requests)
            var resp2 = await svc.SearchProgressiveAsync("Ubuntu 24.04");
            Assert.Equal(countAfterFirst, requestCount);
            Assert.Equal(resp1.Results.Count, resp2.Results.Count);

            // Resetting/reloading config clears search cache
            cfgMgr.ResetToBuiltIn();
            _ = await svc.SearchProgressiveAsync("Ubuntu 24.04");
            Assert.True(requestCount > countAfterFirst);
        }
        finally
        {
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public void SearchService_ParsesYtsExpandedArrayAndTorrentioStreams()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"m2t-yts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfg = new ProviderConfigManager(tempDir).ActiveConfig;
            var ytsProvider = cfg.Providers.FirstOrDefault(p => p.Name == "YTS") ?? new ProviderDefinition
            {
                Name = "YTS",
                Type = "json",
                IdPrefix = "yts",
                BaseUrl = "https://movies-api.accel.li",
                RootKind = "array",
                ItemsPath = "data.movies",
                ExpandArray = "torrents",
                JsonFields = new JsonFieldMap
                {
                    Id = "id",
                    IdTemplate = "yts-{{id}}-{{child.quality}}-{{child.type}}",
                    TitleTemplate = "{{title_long}} [{{child.quality}}] [{{child.type}}] [YTS]",
                    InfoHash = "child.hash",
                    SizeBytes = "child.size_bytes",
                    Seeds = "child.seeds",
                    Peers = "child.peers",
                    Time = "child.date_uploaded_unix",
                    TimeFormat = "unix",
                    Desc = "url"
                }
            };

            const string ytsJson = """
            {
              "status": "ok",
              "data": {
                "movies": [
                  {
                    "id": 1606,
                    "url": "https://yts.pw/movies/inception-2010",
                    "title_long": "Inception (2010)",
                    "torrents": [
                      {
                        "hash": "224BF45881252643DFC2E71ABC7B2660A21C68C4",
                        "quality": "1080p",
                        "type": "bluray",
                        "seeds": 120,
                        "peers": 45,
                        "size_bytes": 1986422374,
                        "date_uploaded_unix": 1446333279
                      },
                      {
                        "hash": "CE9156EB497762F8B7577B71C0647A4B0C3423E1",
                        "quality": "2160p",
                        "type": "bluray",
                        "seeds": 80,
                        "peers": 20,
                        "size_bytes": 5368709120,
                        "date_uploaded_unix": 1446333279
                      }
                    ]
                  }
                ]
              }
            }
            """;

            using (var doc = JsonDocument.Parse(ytsJson))
            {
                var items = SearchService.ParseJsonProviderDocument(ytsProvider, doc.RootElement, cfg.DefaultTrackers);
                Assert.Equal(2, items.Count);
                Assert.Equal("Inception (2010) [1080p] [bluray] [YTS]", items[0].Title);
                Assert.Equal(120, items[0].Seeds);
                Assert.Equal(45, items[0].Peers);
                Assert.Contains("224BF45881252643DFC2E71ABC7B2660A21C68C4", items[0].Magnet);
                Assert.Equal("Inception (2010) [2160p] [bluray] [YTS]", items[1].Title);
            }

            const string torrentioJson = """
            {
              "streams": [
                {
                  "name": "Torrentio\n4k HDR",
                  "title": "Inception 2010 PROPER Bluray 2160p AV1 HDR10\n👤 327 💾 8.91 GB ⚙️ 1337x",
                  "infoHash": "2849211f150e966ef7924f43aec22727a644e10d",
                  "sources": ["tracker:udp://tracker.opentrackr.org:1337/announce", "dht:2849211f150e966ef7924f43aec22727a644e10d"]
                }
              ]
            }
            """;

            using (var tDoc = JsonDocument.Parse(torrentioJson))
            {
                var streams = SearchService.ParseTorrentioStreamsJson(tDoc.RootElement, cfg.DefaultTrackers);
                Assert.Single(streams);
                Assert.Equal("Torrentio", streams[0].Provider);
                Assert.Equal("Inception 2010 PROPER Bluray 2160p AV1 HDR10", streams[0].Title);
                Assert.Equal(327, streams[0].Seeds);
                Assert.True(streams[0].SizeBytes > 8_000_000_000L);
                Assert.Contains("2849211f150e966ef7924f43aec22727a644e10d", streams[0].Magnet);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task TorrentEngineService_SupportsDotTorrentFileAndAggregateStatsAndEta()
    {
        Assert.Equal("Done", TorrentEngineService.FormatEta(0, 1000, isComplete: true, isPaused: false));
        Assert.Equal("Paused", TorrentEngineService.FormatEta(1000, 500, isComplete: false, isPaused: true));
        Assert.Equal("∞", TorrentEngineService.FormatEta(1000, 0, isComplete: false, isPaused: false));
        Assert.Equal("45s", TorrentEngineService.FormatEta(45_000, 1_000, isComplete: false, isPaused: false));
        Assert.Equal("2m 5s", TorrentEngineService.FormatEta(125_000, 1_000, isComplete: false, isPaused: false));

        var settingsSvc = CreateIsolatedSettings(out var appData);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        var srcDir = Path.Combine(Path.GetTempPath(), $"m2t-dot-src-{Guid.NewGuid():N}");
        var dlDir = Path.Combine(Path.GetTempPath(), $"m2t-dot-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dlDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(srcDir, "sample.mp4"), new byte[64 * 1024]);
            var creator = new MonoTorrent.TorrentCreator(MonoTorrent.TorrentType.V1Only);
            var dict = creator.Create(new MonoTorrent.TorrentFileSource(srcDir));
            var torrentFilePath = Path.Combine(srcDir, "sample.torrent");
            await File.WriteAllBytesAsync(torrentFilePath, dict.Encode());

            var vm = await engine.StartDownloadFromTorrentFileAsync(torrentFilePath, null, dlDir);
            Assert.NotNull(vm);
            Assert.True(vm.CanPlay);
            Assert.Equal(64 * 1024, vm.TotalBytes);

            var stats = engine.GetAggregateStats();
            Assert.Equal(1, stats.TotalCount);
            Assert.True(stats.ActiveCount >= 1);

            await engine.ApplyRuntimeSettingsAsync(new AppSettings
            {
                MaxDownloadRateKBps = 2048,
                MaxUploadRateKBps = 512,
                MaxConnections = 400
            });
            Assert.Equal(2048 * 1024, engine.EngineSettings.MaximumDownloadRate);
            Assert.Equal(512 * 1024, engine.EngineSettings.MaximumUploadRate);
            Assert.Equal(400, engine.EngineSettings.MaximumConnections);

            await engine.RemoveDownloadAsync(vm.Id, deleteData: true);
        }
        finally
        {
            await engine.DisposeAsync();
            TryDeleteDir(srcDir);
            TryDeleteDir(dlDir);
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public void TorrentMediaHttpServer_ComputesContiguousBufferedAheadFraction()
    {
        var file = new FakeTorrentFile
        {
            Path = "movie.mp4",
            StartPieceIndex = 0,
            EndPieceIndex = 9,
            PieceCount = 10,
            Length = 10L * 1024 * 1024,
            OffsetInTorrent = 0
        };

        var bf = new MonoTorrent.BitField(10);
        bf[0] = true;
        bf[1] = true;
        bf[2] = true;
        bf[3] = true;
        // gap at piece 4
        bf[9] = true;

        var bufferedEnd = TorrentMediaHttpServer.ComputeContiguousBufferedEndFraction(file, bf, 1024 * 1024, playbackFraction: 0.1);
        Assert.Equal(0.4, bufferedEnd, precision: 3);
    }

    [Fact]
    public void TorrentMediaHttpServer_BufferRanges_SeparateVerifiedFromInProgressPiece()
    {
        var file = new FakeTorrentFile
        {
            Path = "movie.mp4",
            StartPieceIndex = 0,
            EndPieceIndex = 9,
            PieceCount = 10,
            Length = 10L * 1024 * 1024,
            OffsetInTorrent = 0
        };

        var bf = new MonoTorrent.BitField(10);
        bf[0] = true;
        bf[1] = true;
        bf[2] = true;
        bf[3] = true;
        // piece 4 is downloading: 256 KiB of 1 MiB received; piece 9 already verified (not contiguous)
        bf[9] = true;

        var ranges = TorrentMediaHttpServer.ComputeBufferRanges(
            file, bf, 1024 * 1024, playbackFraction: 0.1, partialPieceBytes: p => p == 4 ? 256 * 1024 : 0);

        Assert.Equal(0.4, ranges.VerifiedEnd, precision: 3);
        Assert.Equal(0.425, ranges.InProgressEnd, precision: 3);

        // No partial data yet: both stages coincide
        var none = TorrentMediaHttpServer.ComputeBufferRanges(file, bf, 1024 * 1024, 0.1, _ => 0);
        Assert.Equal(none.VerifiedEnd, none.InProgressEnd, precision: 6);

        // Playhead inside the missing piece: in-progress never falls behind the verified/playhead position
        var atGap = TorrentMediaHttpServer.ComputeBufferRanges(file, bf, 1024 * 1024, 0.45, p => p == 4 ? 128 * 1024 : 0);
        Assert.True(atGap.InProgressEnd >= atGap.VerifiedEnd);
        Assert.Equal(0.45, atGap.VerifiedEnd, precision: 3);
    }

    [Fact]
    public void FastStreamingPieceRequester_ActiveTailSeekNotStarvedByFocusPiece()
    {
        var file = new FakeTorrentFile
        {
            Path = "movie.mkv",
            StartPieceIndex = 0,
            EndPieceIndex = 49,
            PieceCount = 50,
            Length = 50L * 1024 * 1024,
            OffsetInTorrent = 0,
            Priority = MonoTorrent.Priority.Highest
        };
        // 1 MiB pieces = 64 blocks per piece, exceeding peer PreferredRequestAmount (16)
        var data = new FakeRequesterData([file], pieceCount: 50, pieceLength: 1024 * 1024);
        var enqueuer = new FakeEnqueuer();
        var requester = new FastStreamingPieceRequester();
        requester.Initialise(data, enqueuer, [new MonoTorrent.BitField(50)]);
        requester.ConfigureTarget(file, enableTailProbe: false);

        // Simulate demux_mkv seeking to EOF for SeekHead/Tags while piece 0..49 are not downloaded yet
        requester.SetTailProbe(file, file.Length - 4096);

        var available = new MonoTorrent.BitField(50);
        available.SetAll(true);
        var peer = new FakePeerRequester(preferredAmount: 16);

        requester.AddRequests(peer, available, []);

        Assert.Contains(enqueuer.Segments, s => s.PieceIndex == 49);
    }

    // ─── Test Doubles ────────────────────────────────────────────────────────

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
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
        public List<MonoTorrent.PiecePicking.PieceSegment> Segments { get; } = new();
        public void EnqueueRequest(MonoTorrent.PiecePicking.IRequester peer, MonoTorrent.PiecePicking.PieceSegment segment) => Segments.Add(segment);
        public void EnqueueRequests(MonoTorrent.PiecePicking.IRequester peer, Span<MonoTorrent.PiecePicking.PieceSegment> segments)
        {
            foreach (var s in segments) Segments.Add(s);
        }
        public void EnqueueCancellation(MonoTorrent.PiecePicking.IRequester peer, MonoTorrent.PiecePicking.PieceSegment segment) { }
        public void EnqueueCancellations(MonoTorrent.PiecePicking.IRequester peer, Span<MonoTorrent.PiecePicking.PieceSegment> segments) { }
    }

    private sealed class FakePeerRequester(int preferredAmount) : MonoTorrent.PiecePicking.IRequester
    {
        public int AmRequestingPiecesCount { get; set; }
        public bool CanRequestMorePieces => AmRequestingPiecesCount < MaxPendingRequests;
        public long DownloadSpeed => 1_000_000;
        public List<int> IsAllowedFastPieces { get; } = new();
        public bool IsChoking => false;
        public int MaxPendingRequests => 64;
        public int RepeatedHashFails => 0;
        public List<int> SuggestedPieces { get; } = new();
        public bool SupportsFastPeer => true;
        public bool CanCancelRequests => true;
        public int PreferredRequestAmount(int pieceLength) => preferredAmount;
    }
}
