using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using MyTorrent.Desktop.Platform;
using MyTorrent.Desktop.Services;
using MyTorrent.Desktop.Views;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.Desktop;

public partial class App : Application
{
    public static SingleInstanceService? SingleInstance { get; set; }
    public static string[] StartupArgs { get; set; } = Array.Empty<string>();

    private SettingsService? _settingsService;
    private AppSettings? _settings;
    private ProviderConfigManager? _providerConfigManager;
    private SearchService? _searchService;
    private TorrentEngineService? _engine;
    private IPlatformIntegration? _platform;
    private DesktopPlatformHost? _platformHost;
    private MainShellViewModel? _shellVm;
    private MainWindow? _mainWindow;
    private TrayIcon? _trayIcon;
    private NativeMenu? _trayMenu;
    private NativeMenuItem? _trayStatusHeaderItem;
    private readonly List<NativeMenuItemBase> _trayDynamicItems = new();
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private string _lastTrayMenuSignature = string.Empty;
    private bool _isShuttingDown;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _settingsService = new SettingsService();
            _settings = _settingsService.Load();
            _providerConfigManager = new ProviderConfigManager(_settingsService.AppDataDirectory);
            _searchService = new SearchService(_providerConfigManager);
            _engine = new TorrentEngineService(
                _settingsService,
                uiDispatcher: action =>
                {
                    if (Dispatcher.UIThread.CheckAccess()) action();
                    else Dispatcher.UIThread.Post(action);
                },
                trackersProvider: () => _searchService.GetAllActivePublicTrackers(),
                isOnUiThread: () => Dispatcher.UIThread.CheckAccess());

            _platform = PlatformIntegrationFactory.Create();
            _platformHost = new DesktopPlatformHost(
                _platform,
                _settings,
                _engine,
                getMainWindow: () => _mainWindow,
                onTrayStatsUpdated: UpdateTrayTooltip);

            _shellVm = new MainShellViewModel(
                _settingsService,
                _settings,
                _providerConfigManager,
                _searchService,
                _engine,
                _platformHost);

            _mainWindow = new MainWindow(
                _shellVm,
                _platform,
                shouldHideToTrayOnClose: ShouldHideToTrayOnClose,
                onActuallyClosing: () => _ = ShutdownGracefullyAsync(desktop));

            desktop.MainWindow = _mainWindow;

            SetupTrayIcon(desktop);
            SetupNativeMenu(desktop);
            WireDeepLinksAndSingleInstance();

            desktop.ShutdownRequested += (_, _) => _ = CleanupEngineAsync();

            _ = InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAsync()
    {
        if (_engine == null || _shellVm == null) return;
        await _engine.InitializeAsync();
        await _shellVm.InitializeAsync();

        foreach (var arg in StartupArgs)
        {
            if (IsSupportedPayload(arg))
                await _shellVm.HandleIncomingPayloadAsync(arg);
        }
    }

    private bool ShouldHideToTrayOnClose()
    {
        if (_settings == null) return false;
        return _settings.CloseToTrayBehavior switch
        {
            "Always" => true,
            "Never" => false,
            _ => (_platformHost?.IsPlayerOpen ?? false) || (_engine?.HasActiveDownloads ?? false)
        };
    }

    private void ShowMainWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_mainWindow == null) return;
            if (!_mainWindow.IsVisible)
                _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
        });
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://MyTorrent/Assets/icon.png"));
            _trayMenu = new NativeMenu();

            _trayStatusHeaderItem = new NativeMenuItem("No Active Downloads") { IsEnabled = false };
            _trayMenu.Add(_trayStatusHeaderItem);
            _trayMenu.Add(new NativeMenuItemSeparator());

            var showItem = new NativeMenuItem("Show MyTorrent");
            showItem.Click += (_, _) => ShowMainWindow();
            _trayMenu.Add(showItem);

            var playerItem = new NativeMenuItem("Show Video Player");
            playerItem.Click += (_, _) => _platformHost?.FocusPlayerWindow();
            _trayMenu.Add(playerItem);

            _trayMenu.Add(new NativeMenuItemSeparator());

            var pauseResumeItem = new NativeMenuItem("Pause / Resume All Downloads");
            pauseResumeItem.Click += async (_, _) => await TogglePauseResumeAllAsync();
            _trayMenu.Add(pauseResumeItem);

            _trayMenu.Add(new NativeMenuItemSeparator());

            var quitItem = new NativeMenuItem("Quit MyTorrent");
            quitItem.Click += (_, _) => _ = ShutdownGracefullyAsync(desktop);
            _trayMenu.Add(quitItem);

            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "MyTorrent",
                Menu = _trayMenu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => ShowMainWindow();
            TrayIcon.SetIcons(this, [_trayIcon]);
        }
        catch
        {
            // Graceful fallback in headless/CI environments without system tray
        }
    }

    private void UpdateTrayMenuInPlace(AggregateDownloadStats stats)
    {
        if (_trayMenu == null || _trayStatusHeaderItem == null) return;
        try
        {
            if (stats.TotalCount > 0)
            {
                _trayStatusHeaderItem.Header = stats.ActiveCount > 0
                    ? $"Downloading ({stats.ActiveCount}) · ↓ {SearchService.HumanizeSize(stats.TotalDownloadRateBytes)}/s · {stats.WeightedProgressPct:0.0}%"
                    : $"Transfers ({stats.TotalCount}) · {stats.WeightedProgressPct:0.0}%";
            }
            else
            {
                _trayStatusHeaderItem.Header = "No Active Downloads";
            }

            // Remove old dynamic download rows from the SAME NativeMenu instance
            foreach (var old in _trayDynamicItems)
                _trayMenu.Items.Remove(old);
            _trayDynamicItems.Clear();

            if (_engine != null && stats.TotalCount > 0)
            {
                var activeItems = _engine.Downloads
                    .Where(d => !d.IsComplete)
                    .Take(5)
                    .ToList();

                var insertIndex = 1; // right below _trayStatusHeaderItem
                foreach (var dl in activeItems)
                {
                    var shortName = dl.Name.Length > 34 ? dl.Name[..33] + "…" : dl.Name;
                    var speed = dl.IsPaused ? "Paused" : $"↓ {SearchService.HumanizeSize(dl.DownloadRateBytes)}/s";
                    var row = new NativeMenuItem($"  {shortName} — {dl.ProgressPct:0.0}% · {speed}");
                    row.Click += (_, _) =>
                    {
                        ShowMainWindow();
                        _shellVm?.SelectTabCommand.Execute("Downloads");
                    };
                    _trayMenu.Items.Insert(insertIndex++, row);
                    _trayDynamicItems.Add(row);
                }
            }
        }
        catch
        {
            // Never crash on native tray menu mutation edge cases
        }
    }

    private void SetupNativeMenu(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_platform == null || _shellVm == null || _platformHost == null) return;
        _platform.ConfigureNativeMenu(this, new NativeMenuActions(
            ShowMainWindow: ShowMainWindow,
            OpenMagnetDialog: () => { ShowMainWindow(); _shellVm.OpenMagnetModal(); },
            OpenTorrentFile: () => { ShowMainWindow(); _ = _shellVm.OpenTorrentFilePromptAsync(); },
            TogglePlayback: () => _platformHost.TriggerPlayerPlayPause(),
            SeekBackward: () => _platformHost.TriggerPlayerSeek(-10_000),
            SeekForward: () => _platformHost.TriggerPlayerSeek(10_000),
            ToggleFullscreen: () => _platformHost.TriggerPlayerFullscreen(),
            ShowPlayer: () => _platformHost.FocusPlayerWindow(),
            PauseOrResumeAll: () => _ = TogglePauseResumeAllAsync(),
            OpenSettings: () => { ShowMainWindow(); _shellVm.SelectTabCommand.Execute("Settings"); },
            QuitApp: () => _ = ShutdownGracefullyAsync(desktop)));
    }

    private void WireDeepLinksAndSingleInstance()
    {
        // macOS AppleEvents (magnet: URLs & .torrent file open) via Avalonia IActivatableLifetime
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, e) =>
            {
                if (e is ProtocolActivatedEventArgs proto && proto.Uri != null)
                {
                    ShowMainWindow();
                    _ = _shellVm?.HandleIncomingPayloadAsync(proto.Uri.AbsoluteUri);
                }
                else if (e is FileActivatedEventArgs fileArgs)
                {
                    ShowMainWindow();
                    foreach (var f in fileArgs.Files)
                    {
                        var path = f.Path?.LocalPath;
                        if (!string.IsNullOrWhiteSpace(path))
                            _ = _shellVm?.HandleIncomingPayloadAsync(path);
                    }
                }
            };
        }

        if (SingleInstance != null)
        {
            SingleInstance.PayloadReceived += payload =>
            {
                ShowMainWindow();
                if (IsSupportedPayload(payload))
                    _ = _shellVm?.HandleIncomingPayloadAsync(payload);
            };
        }
    }

    private void UpdateTrayTooltip(AggregateDownloadStats stats)
    {
        if (_trayIcon == null || _desktop == null) return;
        Dispatcher.UIThread.Post(() =>
        {
            _trayIcon.ToolTipText = stats.ActiveCount > 0
                ? $"MyTorrent — {stats.ActiveCount} active · ↓ {SearchService.HumanizeSize(stats.TotalDownloadRateBytes)}/s · {stats.WeightedProgressPct:0.0}%"
                : "MyTorrent";

            var sig = $"{stats.ActiveCount}|{stats.TotalCount}|{stats.WeightedProgressPct:0.0}|{SearchService.HumanizeSize(stats.TotalDownloadRateBytes)}|" +
                      string.Join(";", (_engine?.Downloads.Where(d => !d.IsComplete).Take(5) ?? [])
                          .Select(d => $"{d.Id}:{d.ProgressPct:0.0}:{d.IsPaused}:{SearchService.HumanizeSize(d.DownloadRateBytes)}"));

            if (!string.Equals(sig, _lastTrayMenuSignature, StringComparison.Ordinal))
            {
                _lastTrayMenuSignature = sig;
                UpdateTrayMenuInPlace(stats);
            }
        });
    }

    private async Task TogglePauseResumeAllAsync()
    {
        if (_engine == null) return;
        if (_engine.HasActiveDownloads)
            await _engine.PauseAllActiveDownloadsAsync();
        else
            await _engine.ResumeAllDownloadsAsync();
    }

    private static bool IsSupportedPayload(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        return t.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) ||
               (t.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(t));
    }

    private async Task ShutdownGracefullyAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try
        {
            if (_platformHost != null)
                await _platformHost.ClosePlayerWindowAsync();
            await CleanupEngineAsync();
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { _trayIcon?.Dispose(); } catch { }
                _mainWindow?.ForceCloseWindow();
                desktop.Shutdown();
            });
        }
    }

    private async Task CleanupEngineAsync()
    {
        try
        {
            if (_engine != null)
            {
                await _engine.DisposeAsync();
                _engine = null;
            }
        }
        catch { }
        try
        {
            SingleInstance?.Dispose();
            SingleInstance = null;
        }
        catch { }
    }
}
