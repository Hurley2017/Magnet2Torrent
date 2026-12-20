using MyTorrent.Desktop.Platform;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;
using MyTorrent.UI.ViewModels;
using Xunit;

namespace MyTorrent.Tests;

[Collection("TorrentEngine")]
public class PlayerAndPlatformTests
{
    [Fact]
    public void LibMpvCore_InitializesAndSupportsBrightnessVolumeSpeed()
    {
        try
        {
            MpvBootstrap.Initialize();
            using var videoView = new MyTorrent.Desktop.Controls.MpvVideoView();
            videoView.EnsureInitialized(hardwareDecoding: true, preferredAudioLang: "eng", preferredSubLang: "eng");
            Assert.True(videoView.IsMpvInitialized);

            videoView.SetBrightness(1.25f);
            videoView.SetVolume(85, muted: false);
            videoView.SetSpeed(1.25f);
            videoView.SetAudioTrack(1);
            videoView.SetSubtitleTrack(-1);
            // Calling LoadMedia before an OpenGL render context exists must queue cleanly without
            // triggering vo=libmpv "No render context set" errors.
            videoView.LoadMedia("http://127.0.0.1:1/stream/test.mkv");
            Assert.Null(videoView.LastEndFileError);

            var snap = videoView.PollStateAndDrainEvents(out _, out _);
            Assert.Equal(0, snap.TrackCount);
            Assert.Null(videoView.LastEndFileError);
        }
        catch (DllNotFoundException)
        {
            // Native libmpv not present (e.g. fresh checkout before fetch-libmpv.* was run, or a
            // headless runner without system libmpv2): fall back to verifying player view-model logic.
            var vm = new PlayerViewModel();
            Assert.True(vm.HandleKeyShortcut("Up", shift: true, ctrl: false));
            Assert.Equal(1.10f, vm.Brightness, precision: 2);
            vm.SetVolumeValue(85);
            Assert.Equal(85, vm.Volume);
        }
    }

    [Fact]
    public void BuiltInPlayerControl_LoadsAndAnimatesBufferingWithoutCrash()
    {
        var vm = new PlayerViewModel();
        vm.ShowConnecting("Test Stream Movie");
        Assert.Equal("Test Stream Movie", vm.Title);
        Assert.True(vm.IsBuffering);
        Assert.True(vm.IsHudVisible);

        vm.UpdateStreamStats("Connecting… ↓ 2.5 MB/s", 42, bufferedEndFraction: 0.42);
        Assert.Equal(42, vm.BufferingPercent);
        Assert.Equal(0.42, vm.BufferedFraction, precision: 3);
        Assert.Equal("Connecting… ↓ 2.5 MB/s", vm.BufferingLabel);

        vm.UpdatePlaybackTime(90_000, 3_661_000);
        Assert.Equal("01:30", vm.ElapsedText);
        Assert.Equal("01:01:01", vm.DurationText);

        Assert.False(vm.IsMidPlaybackBuffering);
        vm.IsBuffering = false;

        // Short seek/refresh stall (< 1s) must not flash the buffering loader
        vm.UpdateMidPlaybackBuffering(isStalled: true, isPausedForCache: false, cacheBufferingPercent: 100, nowTicksMs: 1_000);
        vm.UpdateMidPlaybackBuffering(isStalled: true, isPausedForCache: false, cacheBufferingPercent: 100, nowTicksMs: 1_700);
        Assert.False(vm.IsMidPlaybackBuffering);

        // Quick recovery resets the debounce timer
        vm.UpdateMidPlaybackBuffering(isStalled: false, isPausedForCache: false, cacheBufferingPercent: 100, nowTicksMs: 1_800);
        Assert.False(vm.IsMidPlaybackBuffering);

        // Sustained stall >= 1s shows loader; seeking without cache% shows "Buffering…"
        vm.UpdateMidPlaybackBuffering(isStalled: true, isPausedForCache: false, cacheBufferingPercent: 100, nowTicksMs: 2_000);
        Assert.False(vm.IsMidPlaybackBuffering);
        vm.UpdateMidPlaybackBuffering(isStalled: true, isPausedForCache: true, cacheBufferingPercent: 65, nowTicksMs: 3_050);
        Assert.True(vm.IsMidPlaybackBuffering);
        Assert.Equal("Buffering… 65%", vm.MidPlaybackBufferingText);

        vm.UpdateMidPlaybackBuffering(isStalled: true, isPausedForCache: false, cacheBufferingPercent: 100, nowTicksMs: 3_250);
        Assert.Equal("Buffering…", vm.MidPlaybackBufferingText);

        // Resuming playback hides the loader immediately
        vm.UpdateMidPlaybackBuffering(isStalled: false, isPausedForCache: false, cacheBufferingPercent: 100, nowTicksMs: 3_400);
        Assert.False(vm.IsMidPlaybackBuffering);
    }

    [Fact]
    public void PlayerWindow_SupportsKeyboardControlsAndIndependentCloseWithoutCrash()
    {
        var vm = new PlayerViewModel();
        var closeRequested = false;
        long lastSeekDelta = 0;
        var playPauseCount = 0;

        vm.AudioTracks.Add(new TrackOption(1, "English"));
        vm.AudioTracks.Add(new TrackOption(2, "Japanese"));
        vm.SelectedAudioTrack = vm.AudioTracks[0];

        vm.SubtitleTracks.Add(new TrackOption(-1, "Disabled"));
        vm.SubtitleTracks.Add(new TrackOption(3, "English SRT"));
        vm.SelectedSubtitleTrack = vm.SubtitleTracks[0];

        vm.PlayPauseRequested += () => playPauseCount++;
        vm.SeekRelativeRequested += delta => lastSeekDelta = delta;
        vm.CloseWindowRequested += () => closeRequested = true;

        // F toggles fullscreen, Escape exits fullscreen
        Assert.True(vm.HandleKeyShortcut("F", shift: false, ctrl: false));
        Assert.True(vm.IsFullscreen);
        Assert.True(vm.HandleKeyShortcut("Escape", shift: false, ctrl: false));
        Assert.False(vm.IsFullscreen);

        // BUG-08: Double-clicking HUD buttons must NOT toggle fullscreen; empty video surface DOES
        vm.ProcessSurfacePointerPress(isOnHudControl: true, clickCount: 2);
        Assert.False(vm.IsFullscreen);
        vm.ProcessSurfacePointerPress(isOnHudControl: false, clickCount: 2);
        Assert.True(vm.IsFullscreen);
        Assert.True(vm.HandleKeyShortcut("Escape", shift: false, ctrl: false));
        Assert.False(vm.IsFullscreen);

        // Space play/pause, arrows seek (plain 10s, Shift 3s, Ctrl 60s)
        Assert.True(vm.HandleKeyShortcut("Space", shift: false, ctrl: false));
        Assert.Equal(1, playPauseCount);
        Assert.True(vm.HandleKeyShortcut("Right", shift: false, ctrl: false));
        Assert.Equal(10_000, lastSeekDelta);
        Assert.True(vm.HandleKeyShortcut("Left", shift: true, ctrl: false));
        Assert.Equal(-3_000, lastSeekDelta);
        Assert.True(vm.HandleKeyShortcut("Right", shift: false, ctrl: true));
        Assert.Equal(60_000, lastSeekDelta);

        // Up/Down volume, Shift+Up/Down/R brightness, M mute
        Assert.True(vm.HandleKeyShortcut("Up", shift: false, ctrl: false));
        Assert.Equal(105, vm.Volume);
        Assert.True(vm.HandleKeyShortcut("Up", shift: true, ctrl: false));
        Assert.Equal(1.10f, vm.Brightness, precision: 2);
        Assert.True(vm.HandleKeyShortcut("R", shift: true, ctrl: false));
        Assert.Equal(1.00f, vm.Brightness, precision: 2);
        Assert.True(vm.HandleKeyShortcut("M", shift: false, ctrl: false));
        Assert.True(vm.IsMuted);

        // B cycles audio track, V cycles subtitle track
        Assert.True(vm.HandleKeyShortcut("B", shift: false, ctrl: false));
        Assert.Equal(2, vm.SelectedAudioTrack?.Id);
        Assert.True(vm.HandleKeyShortcut("V", shift: false, ctrl: false));
        Assert.Equal(3, vm.SelectedSubtitleTrack?.Id);

        // [ / ] / OemPlus / Add playback rate (BUG-15)
        Assert.True(vm.HandleKeyShortcut("OemCloseBrackets", shift: false, ctrl: false));
        Assert.Equal(1.25f, vm.PlaybackRate, precision: 2);
        Assert.True(vm.HandleKeyShortcut("Add", shift: false, ctrl: false));
        Assert.Equal(1.0f, vm.PlaybackRate, precision: 2);
        Assert.True(vm.HandleKeyShortcut("OemOpenBrackets", shift: false, ctrl: false));
        Assert.Equal(0.75f, vm.PlaybackRate, precision: 2);
        Assert.True(vm.HandleKeyShortcut("OemPlus", shift: false, ctrl: false));
        Assert.Equal(1.0f, vm.PlaybackRate, precision: 2);

        // S closes player cleanly
        Assert.True(vm.HandleKeyShortcut("S", shift: false, ctrl: false));
        Assert.True(closeRequested);
    }

    [Fact]
    public async Task FilePickerWindow_ClosesSafelyWhenStreamCanceledWhileModal()
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-picker-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        var settingsSvc = new SettingsService(tempAppData);
        var settings = settingsSvc.Load();
        var cfgMgr = new ProviderConfigManager(tempAppData);
        var searchSvc = new SearchService(cfgMgr);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        try
        {
            var host = new FakePlatformHost();
            var shell = new MainShellViewModel(settingsSvc, settings, cfgMgr, searchSvc, engine, host);

            var options = new List<MediaFileOption>
            {
                new() { FileIndex = 0, Name = "ep01.mp4", RelativePath = "ep01.mp4", Length = 1000, SizeFormatted = "1 KB", IsVideo = true },
                new() { FileIndex = 1, Name = "ep02.mp4", RelativePath = "ep02.mp4", Length = 2000, SizeFormatted = "2 KB", IsVideo = true }
            };

            using var cts = new CancellationTokenSource();
            var pickTask = shell.PickMediaFileAsync("Pick Episode", options, cts.Token);

            // Cancel while picker is waiting
            cts.Cancel();
            var completed = await Task.WhenAny(pickTask, Task.Delay(3000));
            Assert.Same(pickTask, completed);
            Assert.Null(await pickTask);
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(tempAppData, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PlayerWindow_CloseSurvivesFailingStopCallbackAndStopsOnce()
    {
        var stopCount = 0;
        var vm = new PlayerViewModel();
        vm.ConfigureCallbacks(() =>
        {
            Interlocked.Increment(ref stopCount);
            throw new InvalidOperationException("Simulated teardown failure");
        });

        await vm.ExecuteStopOnceAsync();
        await vm.ExecuteStopOnceAsync();

        Assert.Equal(1, stopCount);
        Assert.True(vm.HasStoppedStreamOnClose);
    }

    [Fact]
    public async Task PlayerViewModel_InPlayerFilePickerSupportsSelectionFilteringAndCancellation()
    {
        var vm = new PlayerViewModel();
        var options = new List<MediaFileOption>
        {
            new() { FileIndex = 0, Name = "S01E01.Pilot.1080p.mkv", RelativePath = "Season 1/S01E01.Pilot.1080p.mkv", Length = 1_200_000_000, SizeFormatted = "1.12 GB", IsVideo = true },
            new() { FileIndex = 1, Name = "S01E02.Second.1080p.mp4", RelativePath = "Season 1/S01E02.Second.1080p.mp4", Length = 1_100_000_000, SizeFormatted = "1.02 GB", IsVideo = true },
            new() { FileIndex = 2, Name = "Soundtrack.flac", RelativePath = "Extras/Soundtrack.flac", Length = 45_000_000, SizeFormatted = "42.9 MB", IsVideo = false },
            new() { FileIndex = 3, Name = "S01E03.Third.mkv", RelativePath = "Season 1/S01E03.Third.mkv", Length = 1_050_000_000, SizeFormatted = "1001.4 MB", IsVideo = true },
            new() { FileIndex = 4, Name = "S01E04.Fourth.mkv", RelativePath = "Season 1/S01E04.Fourth.mkv", Length = 1_050_000_000, SizeFormatted = "1001.4 MB", IsVideo = true },
            new() { FileIndex = 5, Name = "S01E05.Fifth.mkv", RelativePath = "Season 1/S01E05.Fifth.mkv", Length = 1_050_000_000, SizeFormatted = "1001.4 MB", IsVideo = true }
        };

        Assert.Equal("MKV", options[0].ExtensionBadge);
        Assert.Equal("Season 1", options[0].FolderPath);
        Assert.Equal("FLAC", options[2].ExtensionBadge);
        Assert.Equal("audio-lines", options[2].KindIcon);

        // Selection flow: picker opens in-player, supports filtering, and returns the chosen file
        using var cts1 = new CancellationTokenSource();
        var pickTask1 = vm.PickMediaFileAsync("Season 1 Pack", options, cts1.Token);

        // Wait briefly for dispatcher or synchronous run; in headless xUnit Dispatcher.UIThread may not pump,
        // so directly verify cancellation safety first and selection resolution via command.
        vm.SelectFilePickerOptionCommand.Execute(options[1]);
        var chosen = await pickTask1;
        Assert.NotNull(chosen);
        Assert.Equal(1, chosen!.FileIndex);
        Assert.False(vm.IsFilePickerVisible);

        // Closing player / cancelling token resolves picker cleanly with null without hanging
        using var cts2 = new CancellationTokenSource();
        var pickTask2 = vm.PickMediaFileAsync("Season 1 Pack", options, cts2.Token);
        vm.CancelActiveFilePicker();
        var done = await Task.WhenAny(pickTask2, Task.Delay(2000));
        Assert.Same(pickTask2, done);
        Assert.Null(await pickTask2);
    }

    [Fact]
    public async Task SingleInstanceService_AcquiresLockAndForwardsPayloadToPrimaryInstance()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"m2t-ipc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        using var primary = new SingleInstanceService(dir);
        using var secondary = new SingleInstanceService(dir);
        try
        {
            Assert.True(primary.TryAcquirePrimary());
            Assert.True(primary.IsPrimaryInstance);

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            primary.PayloadReceived += payload => received.TrySetResult(payload);

            // Secondary instance sees primary lock and forwards magnet URI over authenticated loopback IPC
            Assert.False(secondary.TryAcquirePrimary());
            var forwarded = await secondary.ForwardToPrimaryAsync("magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c");
            Assert.True(forwarded);

            var done = await Task.WhenAny(received.Task, Task.Delay(3000));
            Assert.Same(received.Task, done);
            Assert.Equal("magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", await received.Task);
        }
        finally
        {
            primary.Dispose();
            secondary.Dispose();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TorrentEngineService_StartDownloadOnUiThreadDoesNotDeadlock()
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-uithread-{Guid.NewGuid():N}");
        var tempDl = Path.Combine(Path.GetTempPath(), $"m2t-uithread-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        Directory.CreateDirectory(tempDl);
        var settingsSvc = new SettingsService(tempAppData);
        // Simulate Avalonia UI thread where posting to dispatcher without CheckAccess would deadlock on done.Wait()
        var engine = new TorrentEngineService(
            settingsSvc,
            uiDispatcher: _ => throw new InvalidOperationException("Must run inline when already on UI thread"),
            isOnUiThread: () => true);
        await engine.InitializeAsync();
        try
        {
            var magnet = "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c&dn=UiThreadDownloadTest";
            var startTask = engine.StartDownloadAsync(magnet, "UI Thread Test", tempDl);
            var completed = await Task.WhenAny(startTask, Task.Delay(3000));
            Assert.Same(startTask, completed);
            var vm = await startTask;
            Assert.Equal("UI Thread Test", vm.Name);
            Assert.Single(engine.Downloads);
            await engine.RemoveDownloadAsync(vm.Id, deleteData: true);
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(tempAppData, recursive: true); } catch { }
            try { Directory.Delete(tempDl, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SearchService_IsLikelyStreamableTitle_HidesStreamOnNonVideoTorrents()
    {
        // Non-video / software / books MUST NOT show Stream button
        Assert.False(SearchService.IsLikelyStreamableTitle("ubuntu-24.04.1-desktop-amd64.iso"));
        Assert.False(SearchService.IsLikelyStreamableTitle("The Ultimate Ubuntu Handbook: A complete guide to Ubuntu 24.04 (True PDF)"));
        Assert.False(SearchService.IsLikelyStreamableTitle("Windows Vienna Ultimate x64 (01.22.2023 build)"));
        Assert.False(SearchService.IsLikelyStreamableTitle("Cyberpunk 2077 FitGirl Repack"));
        Assert.False(SearchService.IsLikelyStreamableTitle("Photoshop.2025.Installer.dmg"));

        // Movies, series, anime, public-domain videos MUST show Stream button
        Assert.True(SearchService.IsLikelyStreamableTitle("Big Buck Bunny"));
        Assert.True(SearchService.IsLikelyStreamableTitle("Big.Buck.Bunny.1080p.Surround"));
        Assert.True(SearchService.IsLikelyStreamableTitle("Inception 2010 2160p BluRay x265"));
        Assert.True(SearchService.IsLikelyStreamableTitle("Frieren - 01", provider: "SubsPlease"));
        Assert.True(SearchService.IsLikelyStreamableTitle("Ubuntu Documentary 2024 1080p WEB-DL"));
    }

    [Fact]
    public async Task DownloadsViewModel_RemoveDownloadOpensConfirmDialogAndDeletesItem()
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-del-{Guid.NewGuid():N}");
        var tempDl = Path.Combine(Path.GetTempPath(), $"m2t-del-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        Directory.CreateDirectory(tempDl);
        var settingsSvc = new SettingsService(tempAppData);
        var settings = settingsSvc.Load();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();
        try
        {
            ConfirmDialogRequest? openedDialog = null;
            var vm = new DownloadsViewModel(
                engine,
                settings,
                new FakePlatformHost(),
                showConfirmDialog: req => openedDialog = req,
                onPlayDownload: _ => Task.CompletedTask,
                showToastInfo: (_, _) => { },
                showToastError: (_, _) => { });

            var item = await engine.StartDownloadAsync(
                "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c&dn=DeleteTest",
                "Delete Test",
                tempDl);
            Assert.Single(engine.Downloads);

            vm.RemoveDownloadCommand.Execute(item);
            Assert.NotNull(openedDialog);
            Assert.Equal("Remove & Delete Files", openedDialog!.PrimaryLabel);
            Assert.Equal("Keep Files", openedDialog.SecondaryLabel);

            await openedDialog.OnPrimary();
            Assert.Empty(engine.Downloads);
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(tempAppData, recursive: true); } catch { }
            try { Directory.Delete(tempDl, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PlayerViewModel_ShortcutsHelpAndBrightnessResetWork()
    {
        var vm = new PlayerViewModel();
        Assert.False(vm.IsShortcutsHelpOpen);
        Assert.False(vm.IsBrightnessModified);

        Assert.True(vm.HandleKeyShortcut("H", shift: false, ctrl: false));
        Assert.True(vm.IsShortcutsHelpOpen);

        // Escape closes shortcuts help before exiting fullscreen
        Assert.True(vm.HandleKeyShortcut("Escape", shift: false, ctrl: false));
        Assert.False(vm.IsShortcutsHelpOpen);

        // Adjust brightness and reset via command
        Assert.True(vm.HandleKeyShortcut("Up", shift: true, ctrl: false));
        Assert.True(vm.IsBrightnessModified);
        vm.ResetBrightnessCommand.Execute(null);
        Assert.False(vm.IsBrightnessModified);
        Assert.Equal(1.0f, vm.Brightness, precision: 2);
    }

    [Fact]
    public async Task MainShellAndSettingsViewModels_SupportKeyboardShortcutsAndDirtyTracking()
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-ux-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        var settingsSvc = new SettingsService(tempAppData);
        var settings = settingsSvc.Load();
        var cfgMgr = new ProviderConfigManager(tempAppData);
        var searchSvc = new SearchService(cfgMgr);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        try
        {
            var host = new FakePlatformHost();
            var shell = new MainShellViewModel(settingsSvc, settings, cfgMgr, searchSvc, engine, host);
            var focusSearchCount = 0;
            shell.FocusSearchRequested += () => focusSearchCount++;

            Assert.True(shell.HandleGlobalKey("D2", ctrlOrMeta: true, shift: false));
            Assert.True(shell.IsDownloadsTab);

            Assert.True(shell.HandleGlobalKey("F", ctrlOrMeta: true, shift: false));
            Assert.True(shell.IsSearchTab);
            Assert.Equal(1, focusSearchCount);

            Assert.True(shell.HandleGlobalKey("L", ctrlOrMeta: true, shift: false));
            Assert.True(shell.IsMagnetModalVisible);
            Assert.True(shell.HandleGlobalKey("Escape", ctrlOrMeta: false, shift: false));
            Assert.False(shell.IsMagnetModalVisible);

            // Settings dirty tracking + human-readable language mapping + discard
            Assert.False(shell.SettingsVm.HasUnsavedChanges);
            shell.SettingsVm.SelectedAudioLanguage = shell.SettingsVm.LanguageOptions.First(l => l.Code == "jpn");
            Assert.True(shell.SettingsVm.HasUnsavedChanges);
            Assert.Equal("jpn", shell.SettingsVm.PreferredAudioLang);

            shell.SettingsVm.DiscardChangesCommand.Execute(null);
            Assert.False(shell.SettingsVm.HasUnsavedChanges);
            Assert.Equal("eng", shell.SettingsVm.PreferredAudioLang);
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(tempAppData, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DownloadsViewModel_DetailTabsAndCopyFeedbackWork()
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-tabs-{Guid.NewGuid():N}");
        var tempDl = Path.Combine(Path.GetTempPath(), $"m2t-tabs-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        Directory.CreateDirectory(tempDl);
        var settingsSvc = new SettingsService(tempAppData);
        var settings = settingsSvc.Load();
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        try
        {
            var vm = new DownloadsViewModel(
                engine,
                settings,
                new FakePlatformHost(),
                showConfirmDialog: _ => { },
                onPlayDownload: _ => Task.CompletedTask,
                showToastInfo: (_, _) => { },
                showToastError: (_, _) => { });

            var item = await engine.StartDownloadAsync(
                "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c&dn=DetailTabsTest",
                "Detail Tabs Test",
                tempDl);

            Assert.True(item.IsFilesTabActive);
            Assert.False(item.IsPeersTabActive);
            Assert.False(item.IsTrackersTabActive);

            await vm.ToggleExpandFilesCommand.ExecuteAsync(item);
            Assert.True(item.IsFilesExpanded);

            await vm.SelectPeersTabCommand.ExecuteAsync(item);
            Assert.True(item.IsPeersTabActive);

            await vm.SelectTrackersTabCommand.ExecuteAsync(item);
            Assert.True(item.IsTrackersTabActive);
            Assert.True(item.TrackerCount > 0);
            Assert.NotEmpty(item.Trackers);

            await vm.CopyMagnetCommand.ExecuteAsync(item);
            Assert.True(item.IsCopied);
            Assert.Equal("check", item.CopyIconKind);

            await engine.RemoveDownloadAsync(item.Id, deleteData: true);
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(tempAppData, recursive: true); } catch { }
            try { Directory.Delete(tempDl, recursive: true); } catch { }
        }
    }

    private sealed class FakePlatformHost : IAppPlatformHost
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
        public StreamPlaybackContext? LastPlaybackContext { get; private set; }
        public Action<double, double>? LastProgressCallback { get; private set; }

        public void ShowPlayerConnecting(
            string title,
            Func<Task> onStopRequested,
            StreamPlaybackContext? playbackContext = null)
        {
            LastPlaybackContext = playbackContext;
        }
        public Task<MediaFileOption?> PickMediaFileInPlayerAsync(string title, IReadOnlyList<MediaFileOption> options, CancellationToken ct) => Task.FromResult<MediaFileOption?>(options.FirstOrDefault());
        public void ShowPlayerStream(
            ActiveStreamHandle handle,
            Func<Task> onStopRequested,
            Func<int, Task> onSelectEpisode,
            Func<Task<bool>> onSaveToDownloads,
            StreamPlaybackContext? playbackContext = null,
            Action<double, double>? onPlaybackProgress = null)
        {
            LastPlaybackContext = playbackContext;
            LastProgressCallback = onPlaybackProgress;
        }
        public void UpdatePlayerStreamStats(StreamStatsSnapshot stats) { }
        public void FocusPlayerWindow() { }
        public Task ClosePlayerWindowAsync() => Task.CompletedTask;
    }

    [Theory]
    [InlineData("https://example.com/path?q=1", true)]
    [InlineData("http://example.com", true)]
    [InlineData("  https://example.com  ", true)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("magnet:?xt=urn:btih:abc", false)]
    [InlineData("calc.exe", false)]
    [InlineData("C:\\Windows\\System32\\cmd.exe", false)]
    [InlineData("", false)]
    public void UrlGuard_AllowsOnlyHttpAndHttps(string url, bool expected)
    {
        Assert.Equal(expected, UrlGuard.TryGetSafeHttpUrl(url, out var safe));
        Assert.Equal(expected, safe.Length > 0);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2606:4700:4700::1111", false)]
    public void ProviderConfigManager_FlagsPrivateAndLoopbackAddresses(string ip, bool expected)
    {
        Assert.Equal(expected, ProviderConfigManager.IsPrivateOrLoopbackAddress(System.Net.IPAddress.Parse(ip)));
    }

    [Fact]
    public async Task SearchViewModel_DisplaysAllHitsWithout100ItemCap()
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), $"m2t-searchvm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppData);
        var settingsSvc = new SettingsService(tempAppData);
        var settings = settingsSvc.Load();
        var cfgMgr = new ProviderConfigManager(tempAppData);

        var tpbPayload = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0, 130).Select(i => new
        {
            id = (i + 1).ToString(),
            name = $"Big Buck Bunny 2008 1080p Release {i}",
            info_hash = $"{i + 1:x40}",
            size = "1073741824",
            seeders = (500 - i).ToString(),
            leechers = "10",
            added = "1700000000"
        }));

        using var http = new HttpClient(new StubHttpHandler(req =>
        {
            var body = req.RequestUri?.Host.Contains("apibay.org", StringComparison.OrdinalIgnoreCase) == true
                ? tpbPayload
                : "{}";
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            };
        }));

        var searchSvc = new SearchService(cfgMgr, http);
        var engine = new TorrentEngineService(settingsSvc);
        await engine.InitializeAsync();

        try
        {
            var host = new FakePlatformHost();
            var shell = new MainShellViewModel(settingsSvc, settings, cfgMgr, searchSvc, engine, host);
            shell.SearchVm.Query = "Big Buck Bunny";
            await shell.SearchVm.SearchCommand.ExecuteAsync(null);

            Assert.Equal(130, shell.SearchVm.TotalFilteredCount);
            Assert.Equal(130, shell.SearchVm.FilteredResults.Count);
            Assert.False(shell.SearchVm.CanExpandResults);
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(tempAppData, recursive: true); } catch { }
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
