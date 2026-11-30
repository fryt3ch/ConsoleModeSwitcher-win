using System.Text.Json;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Services;

public static class SettingsStore
{
    public static AppSettings Load()
    {
        AppPaths.EnsureCreated();

        AppSettings settings;

        try
        {
            if (File.Exists(AppPaths.ConfigPath))
            {
                var json = File.ReadAllText(AppPaths.ConfigPath);
                settings = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings) ?? new AppSettings();
            }
            else
            {
                settings = new AppSettings();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read config, using defaults", ex);
            settings = new AppSettings();
        }

        Normalize(settings);
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Normalize(settings);
            Directory.CreateDirectory(AppPaths.Root);
            var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
            File.WriteAllText(AppPaths.ConfigPath, json);
            AppLogger.Info($"Settings saved to {AppPaths.ConfigPath}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save settings", ex);
            throw;
        }
    }

    private static void Normalize(AppSettings settings)
    {
        settings.Language = Localizer.Normalize(settings.Language);
        settings.Theme = ThemeService.Normalize(settings.Theme);

        if (string.IsNullOrWhiteSpace(settings.ConsoleMode))
        {
            settings.ConsoleMode = "TV";
        }

        if (string.IsNullOrWhiteSpace(settings.DesktopMode))
        {
            settings.DesktopMode = "Desktop";
        }

        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (settings.GameProfiles is not null)
        {
            foreach (var pair in settings.GameProfiles)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                {
                    continue;
                }

                rules[pair.Key.Trim()] = pair.Value.Trim();
            }
        }

        settings.GameProfiles = rules;

        settings.GracePeriodSeconds = Math.Max(0, settings.GracePeriodSeconds);
        settings.WinHoldSeconds = Math.Max(1, settings.WinHoldSeconds);
        settings.TVStartupSeconds = Math.Max(0, settings.TVStartupSeconds);

        settings.HAServer = string.IsNullOrWhiteSpace(settings.HAServer)
            ? "http://homeassistant.local:8123"
            : settings.HAServer.TrimEnd('/');
        settings.TVEntity = string.IsNullOrWhiteSpace(settings.TVEntity) ? "media_player.tv" : settings.TVEntity;
        settings.TVSource ??= string.Empty;
        settings.TVHdmiUri ??= string.Empty;
        settings.HAToken ??= string.Empty;
    }
}
