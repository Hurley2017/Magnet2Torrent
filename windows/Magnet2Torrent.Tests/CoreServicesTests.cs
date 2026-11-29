using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Magnet2Torrent.Models;
using Magnet2Torrent.Services;
using Xunit;

namespace Magnet2Torrent.Tests;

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
                    Source = new Uri("pack://application:,,,/Magnet2Torrent;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                };
                if (app.Resources.MergedDictionaries.Count == 0)
                    app.Resources.MergedDictionaries.Add(dict);

                var player = new Magnet2Torrent.Controls.BuiltInPlayerControl();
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
}
