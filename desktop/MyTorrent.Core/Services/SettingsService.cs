using System.Runtime.InteropServices;
using System.Text.Json;
using MyTorrent.Models;

namespace MyTorrent.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _saveLock = new();

    public string AppDataDirectory { get; }
    public string SettingsFilePath { get; }

    public SettingsService(string? customAppDataDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(customAppDataDirectory))
        {
            AppDataDirectory = customAppDataDirectory;
            Directory.CreateDirectory(AppDataDirectory);
            SettingsFilePath = Path.Combine(AppDataDirectory, "settings.json");
            return;
        }

        AppDataDirectory = ResolvePlatformAppDataDirectory();
        Directory.CreateDirectory(AppDataDirectory);
        SettingsFilePath = Path.Combine(AppDataDirectory, "settings.json");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            MigrateLegacyDataIfNeeded(localAppData);
        }
    }

    public static string ResolvePlatformAppDataDirectory()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "MyTorrent");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var baseDir = !string.IsNullOrWhiteSpace(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(baseDir, "MyTorrent");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "MyTorrent");
    }

    private void MigrateLegacyDataIfNeeded(string localAppData)
    {
        try
        {
            var legacyDir = Path.Combine(localAppData, "Magnet2Torrent");
            if (!Directory.Exists(legacyDir)) return;

            foreach (var file in new[] { "settings.json", "downloads.json" })
            {
                var src = Path.Combine(legacyDir, file);
                var dst = Path.Combine(AppDataDirectory, file);
                if (File.Exists(src) && !File.Exists(dst))
                    File.Copy(src, dst);
            }
        }
        catch
        {
            // Ignore non-fatal migration errors
        }
    }

    public static string GetDefaultDownloadDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, "Downloads", "MyTorrent");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.DownloadDirectory))
                        loaded.DownloadDirectory = GetDefaultDownloadDirectory();
                    // The desktop UI is dark-only; normalize any older System/Light preference.
                    loaded.ThemeMode = "Dark";
                    if (loaded.MaxConnections <= 0)
                        loaded.MaxConnections = 800;
                    if (string.IsNullOrWhiteSpace(loaded.CloseToTrayBehavior))
                        loaded.CloseToTrayBehavior = "WhenActive";
                    if (string.IsNullOrWhiteSpace(loaded.ProviderConfigUrl))
                        loaded.ProviderConfigUrl = "https://magnet2torrent-iota.vercel.app/providers.json";
                    loaded.RecentSearches ??= new List<string>();
                    loaded.LibraryWatched ??= new List<WatchHistoryEntry>();
                    loaded.Watchlist ??= new List<LibraryItem>();
                    loaded.SearchMediaHistory ??= new List<RecentSearchMediaEntry>();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted file
        }

        return new AppSettings
        {
            TermsAccepted = false,
            DownloadDirectory = GetDefaultDownloadDirectory()
        };
    }

    public void Save(AppSettings settings)
    {
        lock (_saveLock)
        {
            Directory.CreateDirectory(AppDataDirectory);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var tmpPath = SettingsFilePath + $".tmp.{Guid.NewGuid():N}";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, SettingsFilePath, overwrite: true);
        }
    }
}
