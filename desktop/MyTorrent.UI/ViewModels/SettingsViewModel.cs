using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyTorrent.Models;
using MyTorrent.Services;
using MyTorrent.UI.Services;

namespace MyTorrent.UI.ViewModels;

public sealed record LanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly TorrentEngineService _engine;
    private readonly ProviderConfigManager _providerConfigManager;
    private readonly IAppPlatformHost _platformHost;
    private readonly Action _onConsentRevoked;
    private readonly Action _onDownloadDirectoryChanged;
    private readonly Action<string, string> _showToastSuccess;
    private readonly Action<string, string> _showToastError;

    [ObservableProperty] private string _downloadDirectory = string.Empty;
    [ObservableProperty] private string _themeMode = "Dark";
    [ObservableProperty] private int _maxDownloadRateKBps;
    [ObservableProperty] private int _maxUploadRateKBps;
    [ObservableProperty] private int _maxConnections = 800;
    [ObservableProperty] private bool _hardwareDecoding = true;
    [ObservableProperty] private string _preferredAudioLang = "eng";
    [ObservableProperty] private string _preferredSubtitleLang = "eng";
    [ObservableProperty] private string _closeToTrayBehavior = "WhenActive";

    // Dirty state tracking
    private bool _isLoadingSettings;
    [ObservableProperty] private bool _hasUnsavedChanges;

    // Provider Config OTA state
    [ObservableProperty] private string _providerConfigUrl = string.Empty;
    [ObservableProperty] private string _activeProviderVersion = "1.0.0";
    [ObservableProperty] private string _builtInProviderVersion = "1.0.0";
    [ObservableProperty] private string _activeProviderSourceLabel = "Built-in";
    [ObservableProperty] private bool _isUsingDownloadedConfig;
    [ObservableProperty] private bool _isCheckingProviders;
    [ObservableProperty] private string _providerStatusMessage = "Up to date with built-in catalog.";

    public IReadOnlyList<string> ThemeModes { get; } = ["System", "Dark", "Light"];
    public IReadOnlyList<string> CloseBehaviors { get; } = ["WhenActive", "Always", "Never"];
    public IReadOnlyList<LanguageOption> LanguageOptions { get; } =
    [
        new("eng", "English (eng)"),
        new("jpn", "Japanese (jpn)"),
        new("spa", "Spanish (spa)"),
        new("fra", "French (fra)"),
        new("deu", "German (deu)"),
        new("hin", "Hindi (hin)"),
        new("kor", "Korean (kor)"),
        new("und", "Any / Undetermined (und)")
    ];
    public IReadOnlyList<string> LanguagePresets { get; } = ["eng", "jpn", "spa", "fra", "deu", "hin", "kor", "und"];

    [ObservableProperty] private LanguageOption? _selectedAudioLanguage;
    [ObservableProperty] private LanguageOption? _selectedSubtitleLanguage;

    public SettingsViewModel(
        SettingsService settingsService,
        AppSettings settings,
        TorrentEngineService engine,
        ProviderConfigManager providerConfigManager,
        IAppPlatformHost platformHost,
        Action onConsentRevoked,
        Action onDownloadDirectoryChanged,
        Action<string, string> showToastSuccess,
        Action<string, string> showToastError)
    {
        _settingsService = settingsService;
        _settings = settings;
        _engine = engine;
        _providerConfigManager = providerConfigManager;
        _platformHost = platformHost;
        _onConsentRevoked = onConsentRevoked;
        _onDownloadDirectoryChanged = onDownloadDirectoryChanged;
        _showToastSuccess = showToastSuccess;
        _showToastError = showToastError;

        LoadFromSettings();
        RefreshProviderConfigStatus();
        _providerConfigManager.ConfigReloaded += (_, _) => RefreshProviderConfigStatus();
    }

    private void LoadFromSettings()
    {
        _isLoadingSettings = true;
        try
        {
            DownloadDirectory = _settings.DownloadDirectory;
            ThemeMode = _settings.ThemeMode;
            MaxDownloadRateKBps = _settings.MaxDownloadRateKBps;
            MaxUploadRateKBps = _settings.MaxUploadRateKBps;
            MaxConnections = _settings.MaxConnections;
            HardwareDecoding = _settings.HardwareDecoding;
            PreferredAudioLang = _settings.PreferredAudioLang;
            PreferredSubtitleLang = _settings.PreferredSubtitleLang;
            SelectedAudioLanguage = LanguageOptions.FirstOrDefault(l => string.Equals(l.Code, PreferredAudioLang, StringComparison.OrdinalIgnoreCase)) ?? LanguageOptions[0];
            SelectedSubtitleLanguage = LanguageOptions.FirstOrDefault(l => string.Equals(l.Code, PreferredSubtitleLang, StringComparison.OrdinalIgnoreCase)) ?? LanguageOptions[0];
            CloseToTrayBehavior = _settings.CloseToTrayBehavior;
            ProviderConfigUrl = _settings.ProviderConfigUrl;
            HasUnsavedChanges = false;
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void MarkDirtyIfLoaded()
    {
        if (_isLoadingSettings) return;
        HasUnsavedChanges =
            !string.Equals((DownloadDirectory ?? string.Empty).Trim(), _settings.DownloadDirectory, StringComparison.Ordinal) ||
            !string.Equals(ThemeMode, _settings.ThemeMode, StringComparison.Ordinal) ||
            MaxDownloadRateKBps != _settings.MaxDownloadRateKBps ||
            MaxUploadRateKBps != _settings.MaxUploadRateKBps ||
            MaxConnections != _settings.MaxConnections ||
            HardwareDecoding != _settings.HardwareDecoding ||
            !string.Equals(PreferredAudioLang, _settings.PreferredAudioLang, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(PreferredSubtitleLang, _settings.PreferredSubtitleLang, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(CloseToTrayBehavior, _settings.CloseToTrayBehavior, StringComparison.Ordinal) ||
            !string.Equals((ProviderConfigUrl ?? string.Empty).Trim(), _settings.ProviderConfigUrl, StringComparison.Ordinal);
    }

    partial void OnDownloadDirectoryChanged(string value) => MarkDirtyIfLoaded();
    partial void OnThemeModeChanged(string value) => MarkDirtyIfLoaded();
    partial void OnMaxDownloadRateKBpsChanged(int value) => MarkDirtyIfLoaded();
    partial void OnMaxUploadRateKBpsChanged(int value) => MarkDirtyIfLoaded();
    partial void OnMaxConnectionsChanged(int value) => MarkDirtyIfLoaded();
    partial void OnHardwareDecodingChanged(bool value) => MarkDirtyIfLoaded();
    partial void OnCloseToTrayBehaviorChanged(string value) => MarkDirtyIfLoaded();
    partial void OnProviderConfigUrlChanged(string value) => MarkDirtyIfLoaded();
    partial void OnSelectedAudioLanguageChanged(LanguageOption? value)
    {
        if (value != null) PreferredAudioLang = value.Code;
        MarkDirtyIfLoaded();
    }
    partial void OnSelectedSubtitleLanguageChanged(LanguageOption? value)
    {
        if (value != null) PreferredSubtitleLang = value.Code;
        MarkDirtyIfLoaded();
    }

    [RelayCommand]
    private void DiscardChanges()
    {
        LoadFromSettings();
    }

    public void RefreshProviderConfigStatus()
    {
        ActiveProviderVersion = $"v{_providerConfigManager.ActiveVersion}";
        BuiltInProviderVersion = $"v{_providerConfigManager.BuiltInVersion}";
        IsUsingDownloadedConfig = _providerConfigManager.ActiveSource == ProviderConfigSource.Downloaded;
        ActiveProviderSourceLabel = IsUsingDownloadedConfig ? "Downloaded" : "Built-in";
    }

    [RelayCommand]
    private async Task PickDownloadFolderAsync()
    {
        var folder = await _platformHost.PickFolderAsync(DownloadDirectory);
        if (string.IsNullOrWhiteSpace(folder)) return;
        DownloadDirectory = folder;
        await SaveSettingsAsync();
    }

    [RelayCommand]
    private void OpenDownloadFolder()
    {
        Directory.CreateDirectory(DownloadDirectory);
        _platformHost.RevealInFileManager(DownloadDirectory);
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        _settings.DownloadDirectory = string.IsNullOrWhiteSpace(DownloadDirectory)
            ? SettingsService.GetDefaultDownloadDirectory()
            : DownloadDirectory.Trim();
        _settings.ThemeMode = ThemeMode;
        _settings.MaxDownloadRateKBps = Math.Max(0, MaxDownloadRateKBps);
        _settings.MaxUploadRateKBps = Math.Max(0, MaxUploadRateKBps);
        _settings.MaxConnections = Math.Clamp(MaxConnections <= 0 ? 800 : MaxConnections, 50, 2000);
        _settings.HardwareDecoding = HardwareDecoding;
        _settings.PreferredAudioLang = string.IsNullOrWhiteSpace(PreferredAudioLang) ? "eng" : PreferredAudioLang.Trim();
        _settings.PreferredSubtitleLang = string.IsNullOrWhiteSpace(PreferredSubtitleLang) ? "eng" : PreferredSubtitleLang.Trim();
        _settings.CloseToTrayBehavior = CloseToTrayBehavior;
        _settings.ProviderConfigUrl = string.IsNullOrWhiteSpace(ProviderConfigUrl)
            ? "https://magnet2torrent-iota.vercel.app/providers.json"
            : ProviderConfigUrl.Trim();

        _settingsService.Save(_settings);
        HasUnsavedChanges = false;
        _platformHost.ApplyThemeMode(_settings.ThemeMode);
        _onDownloadDirectoryChanged();
        await _engine.ApplyRuntimeSettingsAsync(_settings);
        _showToastSuccess("Settings Saved", "Preferences and engine limits applied.");
    }

    [RelayCommand]
    private async Task CheckProviderUpdatesAsync()
    {
        if (IsCheckingProviders) return;
        IsCheckingProviders = true;
        ProviderStatusMessage = "Checking remote catalog…";
        try
        {
            _settings.ProviderConfigUrl = ProviderConfigUrl.Trim();
            _settingsService.Save(_settings);

            var update = await _providerConfigManager.CheckForUpdateAsync(_settings.ProviderConfigUrl);
            if (update != null)
            {
                ProviderStatusMessage = $"Update available: v{update.AvailableVersion} — click Download Now in the top banner.";
                _showToastSuccess("Provider Update Found", $"v{update.AvailableVersion} is ready to download.");
            }
            else
            {
                ProviderStatusMessage = $"Already on the latest provider catalog (v{_providerConfigManager.ActiveVersion}).";
                _showToastSuccess("Up to Date", $"Provider catalog v{_providerConfigManager.ActiveVersion} is current.");
            }
        }
        catch (Exception ex)
        {
            ProviderStatusMessage = $"Check failed: {ex.Message}";
            _showToastError("Provider Check Failed", ex.Message);
        }
        finally
        {
            IsCheckingProviders = false;
        }
    }

    [RelayCommand]
    private void ResetProvidersToBuiltIn()
    {
        _providerConfigManager.ResetToBuiltIn();
        RefreshProviderConfigStatus();
        ProviderStatusMessage = $"Restored built-in provider catalog (v{_providerConfigManager.BuiltInVersion}).";
        _showToastSuccess("Providers Reset", $"Active catalog restored to built-in v{_providerConfigManager.BuiltInVersion}.");
    }

    [RelayCommand]
    private void RevokeConsent()
    {
        _settings.TermsAccepted = false;
        _settingsService.Save(_settings);
        _onConsentRevoked();
    }
}
