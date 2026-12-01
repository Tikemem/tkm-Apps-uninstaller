using System;
using System.IO;
using System.Text.Json;

namespace TKMAppsUninstaller.UI.Services;

public class UserSettings
{
    public bool IsDarkTheme { get; set; } = false;
    public string? LanguageCode { get; set; }
    public string? SelectedSort { get; set; }
}

public static class UserSettingsService
{
    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TKMAppsUninstaller"
    );

    private static readonly string SettingsFilePath = Path.Combine(SettingsDir, "settings.json");

    public static UserSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var settings = JsonSerializer.Deserialize<UserSettings>(json);
                if (settings != null) return settings;
            }
        }
        catch { }

        return new UserSettings();
    }

    public static void Save(UserSettings settings)
    {
        try
        {
            if (!Directory.Exists(SettingsDir))
            {
                Directory.CreateDirectory(SettingsDir);
            }

            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch { }
    }
}
