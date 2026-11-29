using System;
using System.IO;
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

    public string AppDataDirectory { get; }
    public string SettingsFilePath { get; }

    public SettingsService()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        AppDataDirectory = Path.Combine(localAppData, "MyTorrent");
        Directory.CreateDirectory(AppDataDirectory);
        SettingsFilePath = Path.Combine(AppDataDirectory, "settings.json");
        MigrateLegacyDataIfNeeded(localAppData);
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
        var downloads = Path.Combine(userProfile, "Downloads", "MyTorrent");
        return downloads;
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
        Directory.CreateDirectory(AppDataDirectory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);
    }
}
