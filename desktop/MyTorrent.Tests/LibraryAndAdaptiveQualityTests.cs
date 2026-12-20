using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;
using MyTorrent.UI.ViewModels;
using Xunit;

namespace MyTorrent.Tests;

[Collection("TorrentEngine")]
public class LibraryAndAdaptiveQualityTests
{
    private static SettingsService CreateIsolatedSettings(out string tempAppData)
    {
        tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-lib-{Guid.NewGuid():N}");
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

    [Fact]
    public void MediaQualityHelper_ParsesTiersEstimatesBitrateAndExtractsHash()
    {
        Assert.Equal(QualityTier.Uhd4K, MediaQualityHelper.ParseTier("Inception 2010 2160p BluRay x265"));
        Assert.Equal(QualityTier.Uhd4K, MediaQualityHelper.ParseTier("Show S01E01 4K HDR10"));
        Assert.Equal(QualityTier.Fhd1080p, MediaQualityHelper.ParseTier("Inception 2010 1080p WEB-DL"));
        Assert.Equal(QualityTier.Hd720p, MediaQualityHelper.ParseTier("Inception 2010 720p HDTV"));
        Assert.Equal(QualityTier.Sd480p, MediaQualityHelper.ParseTier("Inception 2010 480p DVDRip"));
        Assert.Equal(QualityTier.Unknown, MediaQualityHelper.ParseTier("Big Buck Bunny"));

        Assert.Equal("4K", MediaQualityHelper.GetLabel(QualityTier.Uhd4K));
        Assert.Equal("1080p", MediaQualityHelper.GetLabel(QualityTier.Fhd1080p));
        Assert.Equal("720p", MediaQualityHelper.GetLabel(QualityTier.Hd720p));
        Assert.Equal("480p", MediaQualityHelper.GetLabel(QualityTier.Sd480p));
        Assert.Equal("SD/Alt", MediaQualityHelper.GetLabel(QualityTier.Unknown, "Plain Title"));

        Assert.Equal("BluRay · x265 · HDR10", MediaQualityHelper.ExtractCodecOrSourceTags("Inception 2010 2160p BluRay x265 HDR10"));
        Assert.Equal("WEB-DL · x264", MediaQualityHelper.ExtractCodecOrSourceTags("Inception 2010 1080p WEB-DL x264"));

        Assert.Equal(
            "dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c",
            MediaQualityHelper.ExtractInfoHashKey("magnet:?xt=urn:btih:DD8255ECDC7CA55FB0BBF81323D87062DB1F6D1C&dn=Test"));
        Assert.Null(MediaQualityHelper.ExtractInfoHashKey("https://example.com/file.torrent"));
    }

    [Fact]
    public void LibraryService_WatchlistWatchHistoryAndEpisodeProgressionPersist()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        try
        {
            var settings = settingsSvc.Load();
            var searchSvc = new SearchService(new ProviderConfigManager(appData));
            var lib = new LibraryService(settingsSvc, settings, searchSvc);

            var movie = new LibraryItem
            {
                ImdbId = "tt1375666",
                Type = "movie",
                Name = "Inception",
                Year = "2010",
                Rating = "8.8",
                Genres = ["Action", "Sci-Fi"],
                SourceReason = "Searched \"Inception\""
            };

            Assert.True(lib.ToggleWatchlist(movie));
            Assert.True(movie.IsInWatchlist);
            Assert.True(lib.IsInWatchlist("tt1375666"));

            // Reload from disk with a fresh SettingsService to confirm persistence
            var reloadedSettings = new SettingsService(appData).Load();
            var libReloaded = new LibraryService(new SettingsService(appData), reloadedSettings, searchSvc);
            Assert.Single(libReloaded.GetWatchlist());
            Assert.True(libReloaded.IsInWatchlist("tt1375666"));

            var series = new LibraryItem
            {
                ImdbId = "tt0903747",
                Type = "series",
                Name = "Breaking Bad",
                Episodes =
                [
                    new() { Id = "tt0903747:1:1", Season = 1, Episode = 1, Title = "Pilot" },
                    new() { Id = "tt0903747:1:2", Season = 1, Episode = 2, Title = "Cat's in the Bag..." },
                    new() { Id = "tt0903747:2:1", Season = 2, Episode = 1, Title = "Seven Thirty-Seven" }
                ]
            };

            var watchKey = LibraryService.MakeWatchKey("tt0903747", "series");
            libReloaded.RecordWatchProgress(new WatchHistoryEntry
            {
                Key = watchKey,
                ImdbId = "tt0903747",
                Type = "series",
                Title = "Breaking Bad",
                EpisodeTitle = "Pilot",
                Season = 1,
                Episode = 1,
                PositionSeconds = 600,
                DurationSeconds = 2700,
                LastQualityLabel = "1080p",
                LastMagnetUri = "magnet:?xt=urn:btih:1111111111111111111111111111111111111111"
            });

            // Unfinished S01E01 resumes at 600s
            var pref1 = libReloaded.ResolvePreferredEpisodeForItem(series);
            Assert.NotNull(pref1);
            Assert.Equal((1, 1, 600.0), pref1!.Value);

            libReloaded.AnnotateItem(series);
            Assert.True(series.HasWatchProgress);
            Assert.Equal("Resume S01E01", series.PrimaryActionLabel);

            // Completing S01E01 (>= 92%) automatically advances to S01E02 at 0s
            libReloaded.RecordWatchProgress(new WatchHistoryEntry
            {
                Key = watchKey,
                ImdbId = "tt0903747",
                Type = "series",
                Title = "Breaking Bad",
                Season = 1,
                Episode = 1,
                PositionSeconds = 2550,
                DurationSeconds = 2700
            });

            var pref2 = libReloaded.ResolvePreferredEpisodeForItem(series);
            Assert.NotNull(pref2);
            Assert.Equal((1, 2, 0.0), pref2!.Value);

            // Completing S01E02 advances cleanly across seasons to S02E01
            libReloaded.RecordWatchProgress(new WatchHistoryEntry
            {
                Key = watchKey,
                ImdbId = "tt0903747",
                Type = "series",
                Title = "Breaking Bad",
                Season = 1,
                Episode = 2,
                PositionSeconds = 2600,
                DurationSeconds = 2700
            });

            var pref3 = libReloaded.ResolvePreferredEpisodeForItem(series);
            Assert.NotNull(pref3);
            Assert.Equal((2, 1, 0.0), pref3!.Value);
        }
        finally
        {
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task LibraryService_BuildsHomeCatalogFromSearchHistoryAndResolvesTorrentsAndEpisodes()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        try
        {
            var settings = settingsSvc.Load();
            // Include a non-media ISO term alongside a real movie search
            settings.RecentSearches = ["ubuntu 24.04 iso", "Inception"];
            settingsSvc.Save(settings);

            var handler = CreateMockCatalogAndTorrentHandler();
            using var http = new HttpClient(handler);
            var cfgMgr = new ProviderConfigManager(appData, httpClient: http);
            var searchSvc = new SearchService(cfgMgr, httpClient: http);
            var lib = new LibraryService(settingsSvc, settings, searchSvc);

            var catalog = await lib.BuildHomeCatalogAsync();

            Assert.Equal("Recommended Based on Your Searches", catalog.SearchShelfTitle);
            Assert.Contains(catalog.FromSearchHistory, i => i.Name == "Inception");
            Assert.Contains(catalog.FromSearchHistory, i => i.Name == "Interstellar" && (i.SourceReason?.Contains("Inception") ?? false));
            // Symmetrical search-based recommendations also populate Series when toggling to Series
            Assert.Contains(catalog.FromSearchHistory, i => string.Equals(i.Type, "series", StringComparison.OrdinalIgnoreCase) && i.Name == "Breaking Bad");
            Assert.Contains(catalog.RecommendedMovies, i => i.Name == "The Matrix");
            Assert.Contains(catalog.RecommendedSeries, i => i.Name == "Breaking Bad");

            // Movie resolution filters out ISO / OST and ranks by highest seeder count across all qualities, resolutions & sizes
            var inception = catalog.FromSearchHistory.First(i => i.ImdbId == "tt1375666");
            var (media, candidates) = await lib.ResolveEligibleTorrentsAsync(inception);
            Assert.Equal("Inception", media.Name);
            Assert.Equal(3, candidates.Count);
            Assert.Equal(QualityTier.Fhd1080p, candidates[0].Tier); // 160 seeds
            Assert.Equal(QualityTier.Uhd4K, candidates[1].Tier);    // 85 seeds
            Assert.Equal(QualityTier.Hd720p, candidates[2].Tier);   // 45 seeds
            Assert.Equal(2, candidates[0].PreferredFileIndex);

            // Series episode resolution triggers season-pack fallback when single-episode hits < 3
            var bb = catalog.RecommendedSeries.First(i => i.ImdbId == "tt0903747");
            var fullBb = await lib.GetItemDetailsAsync(bb);
            Assert.Equal(2, fullBb.Episodes.Count);

            var (_, epCandidates) = await lib.ResolveEligibleTorrentsAsync(fullBb, season: 1, episode: 2);
            Assert.Contains(epCandidates, c => c.Title.Contains("S01E02", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(epCandidates, c => c.Title.Contains("Season 1", StringComparison.OrdinalIgnoreCase));

            var options = new List<MediaFileOption>
            {
                new() { FileIndex = 0, Name = "Breaking.Bad.S01E01.mkv", RelativePath = "Season 1/Breaking.Bad.S01E01.mkv", IsVideo = true },
                new() { FileIndex = 1, Name = "Breaking.Bad.S01E02.mkv", RelativePath = "Season 1/Breaking.Bad.S01E02.mkv", IsVideo = true }
            };
            var matchedFile = LibraryService.FindMatchingEpisodeFile(options, season: 1, episode: 2);
            Assert.NotNull(matchedFile);
            Assert.Equal(1, matchedFile!.FileIndex);
        }
        finally
        {
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public void LibraryService_BuildQualityCandidatesForSearch_FiltersUnrelatedTitlesWhenMediaIsNull()
    {
        var chosen = new TorrentResult
        {
            Id = "chosen",
            Title = "Dune Part Two 2024 2160p WEB-DL",
            Provider = "TPB",
            Size = "12 GB",
            SizeBytes = 12_000_000_000L,
            Seeds = 90,
            Magnet = SearchService.BuildMagnet("1111111111111111111111111111111111111111", "Dune 4K")
        };
        var fhd = new TorrentResult
        {
            Id = "fhd",
            Title = "Dune Part Two 2024 1080p BluRay",
            Provider = "YTS",
            Size = "2.2 GB",
            SizeBytes = 2_200_000_000L,
            Seeds = 140,
            Magnet = SearchService.BuildMagnet("2222222222222222222222222222222222222222", "Dune 1080p")
        };
        var unrelated = new TorrentResult
        {
            Id = "other",
            Title = "Completely Different Movie 2024 1080p",
            Provider = "TPB",
            Size = "2 GB",
            SizeBytes = 2_000_000_000L,
            Seeds = 300,
            Magnet = SearchService.BuildMagnet("3333333333333333333333333333333333333333", "Other")
        };

        var (active, ranked) = LibraryService.BuildQualityCandidatesForSearch(chosen, [chosen, fhd, unrelated], media: null);
        Assert.Same(chosen, active.Result);
        Assert.Equal(2, ranked.Count);
        Assert.DoesNotContain(ranked, c => c.Result.Id == "other");
    }

    [Fact]
    public async Task PlayerViewModel_PreservesResumeContextAndClearsStalePositionOnReconnect()
    {
        var c1080 = MakeCandidate("Inception 1080p", QualityTier.Fhd1080p, 2_200_000_000L, 160, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var ctx = new StreamPlaybackContext
        {
            StreamKey = "movie:tt1375666",
            DisplayTitle = "Inception",
            ResumeAtSeconds = 333.0,
            ActiveCandidate = c1080,
            RankedCandidates = [c1080]
        };

        var vm = new PlayerViewModel();
        double flushedProgressSec = -1;
        vm.ConfigureCallbacks(
            onStopRequested: () => Task.CompletedTask,
            playbackContext: ctx,
            onPlaybackProgress: (pos, _) => flushedProgressSec = pos);

        vm.ShowConnecting("Inception");
        Assert.Equal("1080p", vm.ActiveQualityLabel);
        Assert.True(vm.IsBuffering);

        vm.IsBuffering = false;
        vm.UpdatePlaybackTime(542_000, 7_200_000);
        vm.ReportPlaybackProgress(542.0, 7_200.0);
        Assert.Equal(542.0, flushedProgressSec, precision: 1);

        // Verify ShowConnecting resets previous video's PositionMs/DurationMs cleanly
        vm.ShowConnecting("New Movie");
        Assert.Equal(0, vm.PositionMs);
        Assert.Equal(1, vm.DurationMs);
        Assert.True(vm.IsBuffering);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task LibraryViewModel_UsesMoviesSeriesToggleFiltersAndSupportsStreamAndDownloadButtons()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        try
        {
            var settings = settingsSvc.Load();
            settings.RecentSearches = ["Inception"];
            var watchKey = LibraryService.MakeWatchKey("tt1375666", "movie");
            settings.LibraryWatched.Add(new WatchHistoryEntry
            {
                Key = watchKey,
                ImdbId = "tt1375666",
                Type = "movie",
                Title = "Inception",
                Year = "2010",
                Rating = "8.8",
                PositionSeconds = 615, // 10:15
                DurationSeconds = 8880,
                LastQualityLabel = "1080p",
                LastMagnetUri = "magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            });
            settingsSvc.Save(settings);

            var handler = CreateMockCatalogAndTorrentHandler();
            using var http = new HttpClient(handler);
            var cfgMgr = new ProviderConfigManager(appData, httpClient: http);
            var searchSvc = new SearchService(cfgMgr, httpClient: http);
            var lib = new LibraryService(settingsSvc, settings, searchSvc);

            StreamPlaybackContext? launchedContext = null;
            TorrentResult? downloadedResult = null;
            var vm = new LibraryViewModel(
                lib,
                onStartPlayback: ctx =>
                {
                    launchedContext = ctx;
                    return Task.CompletedTask;
                },
                showToastInfo: (_, _) => { },
                showToastError: (_, _) => { },
                onDownloadTorrent: res =>
                {
                    downloadedResult = res;
                    return Task.CompletedTask;
                });

            await vm.EnsureLoadedAsync();
            Assert.True(vm.HasLoadedOnce);
            Assert.True(vm.HasSpotlight);
            Assert.NotNull(vm.SpotlightCard);
            Assert.True(vm.HasMultipleSpotlights);
            var firstSpotlightId = vm.SpotlightCard!.Item.ImdbId;
            vm.NextSpotlightCommand.Execute(null);
            Assert.NotEqual(firstSpotlightId, vm.SpotlightCard.Item.ImdbId);
            vm.PrevSpotlightCommand.Execute(null);
            Assert.Equal(firstSpotlightId, vm.SpotlightCard.Item.ImdbId);
            Assert.True(vm.ContinueWatchingCount == 1);
            Assert.True(vm.HasContinueWatching);
            Assert.True(vm.IsFilterMovie);
            Assert.False(vm.IsFilterSeries);
            Assert.True(vm.HasMovieCards);
            Assert.False(vm.HasSeriesCards);
            Assert.True(vm.HasFromSearchCards);
            Assert.Single(vm.ContinueWatching);

            vm.SetFilterCommand.Execute("Series");
            Assert.True(vm.IsFilterSeries);
            Assert.False(vm.IsFilterMovie);
            Assert.True(vm.HasSeriesCards);
            Assert.True(vm.HasFromSearchCards);
            Assert.False(vm.HasMovieCards);

            // Dynamic pagination on vertical scroll loads additional titles cleanly
            var beforeMoviesCount = vm.FilteredMovieCards.Count;
            vm.SetFilterCommand.Execute("Movie");
            await vm.LoadMoreAsync();
            Assert.True(vm.FilteredMovieCards.Count > beforeMoviesCount);
            Assert.Contains(vm.FilteredMovieCards, c => c.Item.Name == "Blade Runner 2049");
            var inceptionCard = vm.FilteredFromSearchCards.First(c => c.Item.ImdbId == "tt1375666");
            await vm.OpenItemDetailsCommand.ExecuteAsync(inceptionCard);

            Assert.True(vm.IsDetailOpen);
            Assert.True(vm.EligibleCandidates.Count >= 2);
            Assert.Contains("Resume", vm.DetailPlayButtonText);
            Assert.Contains("10:15", vm.DetailPlayButtonText);

            // Download button triggers download callback with highest-seeded option
            await vm.DownloadFromDetailCommand.ExecuteAsync(null);
            Assert.False(vm.IsDetailOpen);
            Assert.NotNull(downloadedResult);
            Assert.Equal(160, downloadedResult!.Seeds);

            // Re-open and test Stream button with highest-seeded option & preserved resume position
            await vm.OpenItemDetailsCommand.ExecuteAsync(inceptionCard);
            await vm.PlayFromDetailCommand.ExecuteAsync(null);
            Assert.False(vm.IsDetailOpen);
            Assert.NotNull(launchedContext);
            Assert.Equal(615.0, launchedContext!.ResumeAtSeconds, precision: 1);
            Assert.Equal(QualityTier.Fhd1080p, launchedContext.ActiveCandidate?.Tier); // 160 seeds
            Assert.True(launchedContext.RankedCandidates.Count >= 3);
        }
        finally
        {
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public async Task MainShellViewModel_SupportsLibraryCtrl4ShortcutAndEscapeDetailClose()
    {
        var settingsSvc = CreateIsolatedSettings(out var appData);
        var settings = settingsSvc.Load();
        var cfgMgr = new ProviderConfigManager(appData);
        var searchSvc = new SearchService(cfgMgr);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        try
        {
            var shell = new MainShellViewModel(settingsSvc, settings, cfgMgr, searchSvc, engine, new StubPlatformHost());

            Assert.True(shell.HandleGlobalKey("D4", ctrlOrMeta: true, shift: false));
            Assert.True(shell.IsLibraryTab);

            Assert.True(shell.HandleGlobalKey("D2", ctrlOrMeta: true, shift: false));
            Assert.True(shell.IsDownloadsTab);

            Assert.True(shell.HandleGlobalKey("NumPad4", ctrlOrMeta: true, shift: false));
            Assert.True(shell.IsLibraryTab);

            shell.LibraryVm.IsDetailOpen = true;
            Assert.True(shell.HandleGlobalKey("Escape", ctrlOrMeta: false, shift: false));
            Assert.False(shell.LibraryVm.IsDetailOpen);
        }
        finally
        {
            await engine.DisposeAsync();
            TryDeleteDir(appData);
        }
    }

    [Fact]
    public void ProceduralCoverGenerator_BuildsDeterministicFallbackWithMissingCoverNotice()
    {
        var coverA1 = ProceduralCoverGenerator.Create("Breaking Bad", "tt0903747", "series");
        var coverA2 = ProceduralCoverGenerator.Create("Breaking Bad", "tt0903747", "series");
        var coverB = ProceduralCoverGenerator.Create("The Matrix", "tt0133093", "movie");

        Assert.Equal("BB", coverA1.Monogram);
        Assert.Equal("MA", coverB.Monogram);
        Assert.Equal("Cover is not available", coverA1.NoticeText);
        Assert.Equal(coverA1.SeedKey, coverA2.SeedKey);
        Assert.Equal(coverA1.GeometricRotationDeg, coverA2.GeometricRotationDeg);
        Assert.NotEqual(coverA1.SeedKey, coverB.SeedKey);

        // Card with missing poster URL immediately surfaces procedural cover
        var cardNoPoster = new LibraryCardViewModel(new LibraryItem
        {
            ImdbId = "tt0000001",
            Type = "movie",
            Name = "No Poster Film",
            Poster = null
        });
        Assert.True(cardNoPoster.IsPosterUnavailable);
        Assert.True(cardNoPoster.ShowProceduralCover);
        Assert.False(cardNoPoster.ShowPosterLoadingPlaceholder);
        Assert.Equal("Cover is not available", cardNoPoster.ProceduralCover.NoticeText);

        // Card with URL starts in loading state, and shows procedural cover if fetch fails
        var cardWithUrl = new LibraryCardViewModel(new LibraryItem
        {
            ImdbId = "tt0000002",
            Type = "movie",
            Name = "Broken Url Film",
            Poster = "https://invalid.example.test/broken.jpg"
        });
        Assert.False(cardWithUrl.IsPosterUnavailable);
        Assert.True(cardWithUrl.ShowPosterLoadingPlaceholder);

        cardWithUrl.IsPosterUnavailable = true;
        Assert.True(cardWithUrl.ShowProceduralCover);
        Assert.False(cardWithUrl.ShowPosterLoadingPlaceholder);

        // WatchHistory card with missing poster also shows procedural cover immediately
        var historyCard = new WatchHistoryCardViewModel(new WatchHistoryEntry
        {
            Key = "movie:tt0000001",
            Title = "No Poster Film",
            Poster = ""
        });
        Assert.True(historyCard.ShowProceduralCover);
        Assert.Equal("NP", historyCard.ProceduralCover.Monogram);
        Assert.Equal("Cover is not available", historyCard.ProceduralCover.NoticeText);
    }

    private static StreamQualityCandidate MakeCandidate(string title, QualityTier tier, long sizeBytes, int seeds, string hash)
    {
        var res = new TorrentResult
        {
            Id = hash[..8],
            Title = title,
            Provider = "TPB",
            Size = SearchService.HumanizeSize(sizeBytes),
            SizeBytes = sizeBytes,
            Seeds = seeds,
            Magnet = SearchService.BuildMagnet(hash, title)
        };
        return new StreamQualityCandidate
        {
            Result = res,
            Tier = tier,
            QualityLabel = MediaQualityHelper.GetLabel(tier, title),
            MagnetUri = res.Magnet
        };
    }

    private static StubHttpHandler CreateMockCatalogAndTorrentHandler()
    {
        var inceptionCatalogJson = """
        {
          "metas": [
            { "id": "tt1375666", "imdb_id": "tt1375666", "type": "movie", "name": "Inception", "releaseInfo": "2010", "poster": "https://images.example.com/inception.jpg" }
          ]
        }
        """;

        var inceptionMetaJson = """
        {
          "meta": {
            "id": "tt1375666",
            "imdb_id": "tt1375666",
            "type": "movie",
            "name": "Inception",
            "releaseInfo": "2010",
            "imdbRating": "8.8",
            "runtime": "148 min",
            "genres": ["Action", "Sci-Fi", "Thriller"],
            "director": ["Christopher Nolan"],
            "cast": ["Leonardo DiCaprio", "Joseph Gordon-Levitt"],
            "description": "A thief who steals corporate secrets through dream-sharing technology."
          }
        }
        """;

        var scifiMoviesJson = """
        {
          "metas": [
            { "id": "tt0816692", "type": "movie", "name": "Interstellar", "releaseInfo": "2014", "genres": ["Sci-Fi", "Adventure"] },
            { "id": "tt0133093", "type": "movie", "name": "The Matrix", "releaseInfo": "1999", "genres": ["Action", "Sci-Fi"] }
          ]
        }
        """;

        var popularMoviesJson = """
        {
          "metas": [
            { "id": "tt0133093", "type": "movie", "name": "The Matrix", "releaseInfo": "1999", "genres": ["Action", "Sci-Fi"] }
          ]
        }
        """;

        var popularMoviesSkipJson = """
        {
          "metas": [
            { "id": "tt1856101", "type": "movie", "name": "Blade Runner 2049", "releaseInfo": "2017", "genres": ["Action", "Sci-Fi"] }
          ]
        }
        """;

        var seriesCatalogJson = """
        {
          "metas": [
            { "id": "tt0903747", "type": "series", "name": "Breaking Bad", "releaseInfo": "2008-2013", "genres": ["Crime", "Drama"] }
          ]
        }
        """;

        var breakingBadMetaJson = """
        {
          "meta": {
            "id": "tt0903747",
            "imdb_id": "tt0903747",
            "type": "series",
            "name": "Breaking Bad",
            "releaseInfo": "2008-2013",
            "imdbRating": "9.5",
            "genres": ["Crime", "Drama"],
            "videos": [
              { "id": "tt0903747:1:1", "season": 1, "episode": 1, "title": "Pilot" },
              { "id": "tt0903747:1:2", "season": 1, "episode": 2, "title": "Cat's in the Bag..." }
            ]
          }
        }
        """;

        var tpbInceptionJson = """
        [
          { "id": "1", "name": "Inception 2010 2160p BluRay x265", "info_hash": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "size": "10737418240", "seeders": "85", "leechers": "10", "added": "1700000000" },
          { "id": "2", "name": "Inception 2010 720p WEB-DL", "info_hash": "cccccccccccccccccccccccccccccccccccccccc", "size": "1073741824", "seeders": "45", "leechers": "5", "added": "1700000000" },
          { "id": "3", "name": "Inception 2010 Soundtrack OST.mp3", "info_hash": "dddddddddddddddddddddddddddddddddddddddd", "size": "100000000", "seeders": "20", "leechers": "2", "added": "1700000000" },
          { "id": "4", "name": "Inception.2010.Game.Setup.iso", "info_hash": "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", "size": "500000000", "seeders": "99", "leechers": "1", "added": "1700000000" }
        ]
        """;

        var torrentioInceptionJson = """
        {
          "streams": [
            {
              "name": "Torrentio\n1080p",
              "title": "Inception 2010 1080p BluRay x264\n👤 160 💾 2.1 GB ⚙️ YTS",
              "infoHash": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
              "fileIdx": 2
            }
          ]
        }
        """;

        var tpbBbEpJson = """
        [
          { "id": "11", "name": "Breaking Bad S01E02 1080p WEB-DL", "info_hash": "1111111111111111111111111111111111111111", "size": "1500000000", "seeders": "40", "leechers": "5", "added": "1700000000" }
        ]
        """;

        var tpbBbSeasonJson = """
        [
          { "id": "12", "name": "Breaking Bad Season 1 Complete 720p BluRay", "info_hash": "2222222222222222222222222222222222222222", "size": "4500000000", "seeders": "75", "leechers": "8", "added": "1700000000" }
        ]
        """;

        return new StubHttpHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? string.Empty;
            string body = "{}";

            if (url.Contains("v3-cinemeta.strem.io", StringComparison.OrdinalIgnoreCase))
            {
                if (url.Contains("/catalog/movie/top/search=Inception", StringComparison.OrdinalIgnoreCase))
                    body = inceptionCatalogJson;
                else if (url.Contains("/meta/movie/tt1375666", StringComparison.OrdinalIgnoreCase))
                    body = inceptionMetaJson;
                else if ((url.Contains("/catalog/movie/top/genre=Sci-Fi", StringComparison.OrdinalIgnoreCase) ||
                          url.Contains("/catalog/movie/top/genre=Action", StringComparison.OrdinalIgnoreCase)) &&
                         url.Contains("/skip=", StringComparison.OrdinalIgnoreCase))
                    body = popularMoviesSkipJson;
                else if (url.Contains("/catalog/movie/top/genre=Sci-Fi", StringComparison.OrdinalIgnoreCase) ||
                         url.Contains("/catalog/movie/top/genre=Action", StringComparison.OrdinalIgnoreCase))
                    body = scifiMoviesJson;
                else if (url.Contains("/catalog/movie/top/skip=", StringComparison.OrdinalIgnoreCase))
                    body = popularMoviesSkipJson;
                else if (url.Contains("/catalog/movie/top", StringComparison.OrdinalIgnoreCase))
                    body = popularMoviesJson;
                else if (url.Contains("/meta/series/tt0903747", StringComparison.OrdinalIgnoreCase))
                    body = breakingBadMetaJson;
                else if (url.Contains("/catalog/series/", StringComparison.OrdinalIgnoreCase) &&
                         !url.Contains("search=", StringComparison.OrdinalIgnoreCase))
                    body = seriesCatalogJson;
            }
            else if (url.Contains("torrentio.strem.fun", StringComparison.OrdinalIgnoreCase))
            {
                if (url.Contains("tt1375666", StringComparison.OrdinalIgnoreCase))
                    body = torrentioInceptionJson;
            }
            else if (url.Contains("apibay.org", StringComparison.OrdinalIgnoreCase))
            {
                if (url.Contains("Inception", StringComparison.OrdinalIgnoreCase))
                    body = tpbInceptionJson;
                else if (url.Contains("Season", StringComparison.OrdinalIgnoreCase))
                    body = tpbBbSeasonJson;
                else if (url.Contains("Breaking", StringComparison.OrdinalIgnoreCase))
                    body = tpbBbEpJson;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        });
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class StubPlatformHost : IAppPlatformHost
    {
        public bool IsMacOS => false;
        public bool IsPlayerOpen => false;
        public string ActivePlayerTitle => string.Empty;
        public event Action<bool, string>? PlayerStateChanged { add { } remove { } }
        public void RevealInFileManager(string path) { }
        public void OpenUrl(string url) { }
        public Task CopyToClipboardAsync(string text) => Task.CompletedTask;
        public Task<string?> PickFolderAsync(string? initialPath) => Task.FromResult<string?>(null);
        public Task<string?> PickTorrentFileAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSubtitleFileAsync() => Task.FromResult<string?>(null);
        public void ApplyThemeMode(string themeMode) { }
        public void UpdateAggregateDownloadStatus(AggregateDownloadStats stats) { }
        public void ShowPlayerConnecting(string title, Func<Task> onStopRequested, StreamPlaybackContext? playbackContext = null) { }
        public Task<MediaFileOption?> PickMediaFileInPlayerAsync(string title, IReadOnlyList<MediaFileOption> options, CancellationToken ct) => Task.FromResult<MediaFileOption?>(options.FirstOrDefault());
        public void ShowPlayerStream(ActiveStreamHandle handle, Func<Task> onStopRequested, Func<int, Task> onSelectEpisode, Func<Task<bool>> onSaveToDownloads, StreamPlaybackContext? playbackContext = null, Action<double, double>? onPlaybackProgress = null) { }
        public void UpdatePlayerStreamStats(StreamStatsSnapshot stats) { }
        public void FocusPlayerWindow() { }
        public Task ClosePlayerWindowAsync() => Task.CompletedTask;
    }
}
