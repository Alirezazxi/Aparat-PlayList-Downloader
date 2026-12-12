using System;
using System.IO;
using System.Text.Json;
using AparatDownloader.Core.Models;

namespace AparatDownloader.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public SettingsService(string? settingsPath = null)
    {
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AparatDownloader");
        _settingsPath = settingsPath ?? Path.Combine(baseDir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded is not null)
                {
                    EnsureDefaults(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to safe defaults if settings file is corrupted.
        }

        var defaults = new AppSettings();
        EnsureDefaults(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        EnsureDefaults(settings);
        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        string json = JsonSerializer.Serialize(settings, JsonOpts);
        File.WriteAllText(_settingsPath, json);
    }

    private static void EnsureDefaults(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.DefaultDownloadDirectory))
        {
            string downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "AparatDownloader");
            s.DefaultDownloadDirectory = downloads;
        }
        s.MaxRetryAttempts = Math.Clamp(s.MaxRetryAttempts, 0, 20);
        s.InitialRetryDelaySeconds = Math.Clamp(s.InitialRetryDelaySeconds, 1, 60);
        s.MaxRetryDelaySeconds = Math.Clamp(s.MaxRetryDelaySeconds, s.InitialRetryDelaySeconds, 300);
        s.SpeedLimitKiloBytesPerSec = Math.Max(0, s.SpeedLimitKiloBytesPerSec);
        s.BaseFontSize = Math.Clamp(s.BaseFontSize, 10, 22);
    }
}
