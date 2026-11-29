using System;
using System.IO;
using System.Text.Json;
using Magnet2Torrent.Models;

namespace Magnet2Torrent.Services;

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
        AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Magnet2Torrent");
        Directory.CreateDirectory(AppDataDirectory);
        SettingsFilePath = Path.Combine(AppDataDirectory, "settings.json");
    }

    public static string GetDefaultDownloadDirectory()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(userProfile, "Downloads", "Magnet2Torrent");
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
