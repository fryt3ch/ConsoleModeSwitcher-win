using System.Text.Json;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Services;

public static class SettingsStore
{
    public static AppSettings Load()
    {
        AppPaths.EnsureCreated();

        string? json = null;
        string? legacyPath = null;
        var hasGameProfiles = false;

        try
        {
            if (File.Exists(AppPaths.ConfigPath))
            {
                json = File.ReadAllText(AppPaths.ConfigPath);

                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });

                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    hasGameProfiles = document.RootElement.TryGetProperty("gameProfiles", out var gameProfiles)
                        && gameProfiles.ValueKind == JsonValueKind.Object;

                    if (document.RootElement.TryGetProperty("gameProfileConfig", out var legacy)
                        && legacy.ValueKind == JsonValueKind.String)
                    {
                        legacyPath = legacy.GetString();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to inspect config before loading", ex);
        }

        AppSettings settings;
        try
        {
            settings = json is null
                ? new AppSettings()
                : JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read config, using defaults", ex);
            settings = new AppSettings();
        }

        Normalize(settings);

        if (!hasGameProfiles)
        {
            MigrateGameProfiles(settings, legacyPath);
        }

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

    private static void MigrateGameProfiles(AppSettings settings, string? legacyPath)
    {
        var imported = GameProfilesStore.LoadLegacy(legacyPath, out var sourcePath);
        if (imported.Count > 0)
        {
            settings.GameProfiles = imported;
        }

        try
        {
            Save(settings);

            if (imported.Count > 0)
            {
                AppLogger.Info($"Migrated {imported.Count} game profile rule(s) into config.json.");
            }

            if (sourcePath is not null && File.Exists(sourcePath))
            {
                try
                {
                    File.Delete(sourcePath);
                    AppLogger.Info($"Deleted legacy GameProfiles.json: {sourcePath}");
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Failed to delete legacy GameProfiles.json: {sourcePath}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to migrate game profile rules into config.json", ex);
        }
    }

    private static void Normalize(AppSettings settings)
    {
        settings.Language = Localizer.Normalize(settings.Language);

        if (string.IsNullOrWhiteSpace(settings.ConsoleMode))
        {
            settings.ConsoleMode = "TV";
        }

        if (string.IsNullOrWhiteSpace(settings.DesktopMode))
        {
            settings.DesktopMode = "Desktop";
        }

        if (string.IsNullOrWhiteSpace(settings.ProfilesDir))
        {
            settings.ProfilesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "MonitorSwitcher",
                "Profiles");
        }

        if (string.IsNullOrWhiteSpace(settings.Tool))
        {
            settings.Tool = Path.Combine("MonitorProfileSwitcher", "MonitorSwitcher.exe");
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
