using System.Text;
using System.Text.Json;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Services;

public static class DisplayProfileStore
{
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, (DateTime MtimeUtc, string Summary)> SummaryCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static string? _summaryLanguage;

    public static void EnsureDirectory() => Directory.CreateDirectory(AppPaths.ProfilesDir);

    public static bool EnsureDesktopProfile(AppSettings settings)
    {
        EnsureDirectory();
        var changed = false;

        if (ListProfileNames().Count == 0)
        {
            if (TryCreateFromCurrent("Desktop", out var createError))
            {
                AppLogger.Info("Created default 'Desktop' display profile.");
            }
            else
            {
                AppLogger.Warn($"Failed to create default 'Desktop' display profile: {createError}");
            }
        }

        if (!Exists(settings.DesktopMode))
        {
            if (!Exists("Desktop"))
            {
                TryCreateFromCurrent("Desktop", out _);
            }

            if (Exists("Desktop"))
            {
                settings.DesktopMode = "Desktop";
                changed = true;
                AppLogger.Info("Desktop profile was missing; DesktopMode set to 'Desktop'.");
            }
        }

        return changed;
    }

    public static IReadOnlyList<string> ListProfileNames()
    {
        EnsureDirectory();

        try
        {
            return Directory
                .EnumerateFiles(AppPaths.ProfilesDir, "*.json", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate display profiles", ex);
            return Array.Empty<string>();
        }
    }

    public static bool Exists(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        try
        {
            return File.Exists(GetPath(name.Trim()));
        }
        catch
        {
            return false;
        }
    }

    public static bool TryCreateFromCurrent(string? rawName, out string? errorKey)
    {
        errorKey = null;

        if (!TryNormalizeName(rawName, out var name, out errorKey))
        {
            return false;
        }

        if (Exists(name))
        {
            errorKey = "ProfileExists";
            return false;
        }

        if (!DisplayProfileService.TryCapture(out var profile, out var error) || profile is null)
        {
            AppLogger.Warn($"Failed to capture display profile '{name}': {error}");
            errorKey = "ProfileCaptureFailed";
            return false;
        }

        try
        {
            EnsureDirectory();
            profile.CreatedUtc = DateTime.UtcNow;
            var json = JsonSerializer.Serialize(profile, AppJsonContext.Default.DisplayProfileFile);
            File.WriteAllText(GetPath(name), json);
            InvalidateSummaryCache();
            AppLogger.Info($"Created display profile '{name}'.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save display profile '{name}'", ex);
            errorKey = "ProfileSaveFailed";
            return false;
        }
    }

    public static bool TryApply(string name, out string? errorKey)
    {
        errorKey = null;

        if (!TryRead(name, out var profile, out errorKey) || profile is null)
        {
            return false;
        }

        if (!DisplayProfileService.TryApply(profile, out var error))
        {
            AppLogger.Warn($"Failed to apply display profile '{name}': {error}");
            errorKey = "ProfileApplyFailed";
            return false;
        }

        AppLogger.Info($"Applied display profile '{name}'.");
        return true;
    }

    public static bool TryRename(string oldName, string? rawNewName, out string? errorKey)
    {
        errorKey = null;

        if (!TryNormalizeName(rawNewName, out var newName, out errorKey))
        {
            return false;
        }

        if (!Exists(oldName))
        {
            errorKey = "ProfileNotFound";
            return false;
        }

        if (Exists(newName))
        {
            errorKey = "ProfileExists";
            return false;
        }

        try
        {
            File.Move(GetPath(oldName), GetPath(newName));
            InvalidateSummaryCache();
            AppLogger.Info($"Renamed display profile '{oldName}' to '{newName}'.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to rename display profile '{oldName}'", ex);
            errorKey = "ProfileRenameFailed";
            return false;
        }
    }

    public static bool TryDelete(string name, out string? errorKey)
    {
        errorKey = null;

        if (!Exists(name))
        {
            errorKey = "ProfileNotFound";
            return false;
        }

        try
        {
            File.Delete(GetPath(name));
            InvalidateSummaryCache();
            AppLogger.Info($"Deleted display profile '{name}'.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to delete display profile '{name}'", ex);
            errorKey = "ProfileDeleteFailed";
            return false;
        }
    }

    public static IReadOnlyList<ProfileListItem> GetProfileItems()
    {
        EnsureDirectory();
        EnsureSummaryLanguage();

        var items = new List<ProfileListItem>();

        try
        {
            foreach (var file in Directory.EnumerateFiles(AppPaths.ProfilesDir, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                items.Add(new ProfileListItem(name, GetCachedSummary(file, name)));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate display profiles for the profile list", ex);
        }

        return items;
    }

    public static string GetProfileSummary(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        if (!Exists(trimmed))
        {
            return Localizer.Format("ProfileNotFound", trimmed);
        }

        EnsureSummaryLanguage();
        return GetCachedSummary(GetPath(trimmed), trimmed);
    }

    public static void InvalidateSummaryCache()
    {
        lock (CacheGate)
        {
            SummaryCache.Clear();
            _summaryLanguage = null;
        }
    }

    private static string GetCachedSummary(string file, string name)
    {
        try
        {
            var mtime = File.GetLastWriteTimeUtc(file);

            lock (CacheGate)
            {
                if (SummaryCache.TryGetValue(file, out var cached) && cached.MtimeUtc == mtime)
                {
                    return cached.Summary;
                }
            }

            var summary = TryReadFile(file, out var profile, out _) && profile is not null
                ? FormatSummary(profile, name)
                : Localizer.Get("ProfileTooltipReadError");

            lock (CacheGate)
            {
                SummaryCache[file] = (mtime, summary);
            }

            return summary;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read display profile summary '{file}'", ex);
            return Localizer.Get("ProfileTooltipReadError");
        }
    }

    private static void EnsureSummaryLanguage()
    {
        var language = Localizer.Instance.Language;

        lock (CacheGate)
        {
            if (_summaryLanguage == language)
            {
                return;
            }

            SummaryCache.Clear();
            _summaryLanguage = language;
        }
    }

    private static bool TryRead(string name, out DisplayProfileFile? profile, out string? errorKey)
    {
        profile = null;
        errorKey = null;

        if (string.IsNullOrWhiteSpace(name) || !Exists(name))
        {
            errorKey = "ProfileNotFound";
            return false;
        }

        return TryReadFile(GetPath(name), out profile, out errorKey);
    }

    private static bool TryReadFile(string path, out DisplayProfileFile? profile, out string? errorKey)
    {
        profile = null;
        errorKey = null;

        try
        {
            var json = File.ReadAllText(path);
            profile = JsonSerializer.Deserialize(json, AppJsonContext.Default.DisplayProfileFile);
            if (profile is null)
            {
                errorKey = "ProfileReadFailed";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read display profile '{path}'", ex);
            errorKey = "ProfileReadFailed";
            return false;
        }
    }

    private static bool TryNormalizeName(string? rawName, out string name, out string? errorKey)
    {
        name = rawName?.Trim() ?? string.Empty;
        errorKey = null;

        if (name.Length == 0)
        {
            errorKey = "ProfileNameRequired";
            return false;
        }

        if (name.Length > 100 ||
            name is "." or ".." ||
            name.EndsWith(' ') ||
            name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            ReservedNames.Contains(name))
        {
            errorKey = "ProfileNameInvalid";
            return false;
        }

        return true;
    }

    private static string GetPath(string name) =>
        Path.Combine(AppPaths.ProfilesDir, name + ".json");

    private static string FormatSummary(DisplayProfileFile profile, string name)
    {
        var builder = new StringBuilder();
        builder.AppendLine(Localizer.Format("ProfileTooltipHeader", name));
        builder.AppendLine(Localizer.Format("ProfileTooltipDisplays", profile.Paths.Count));

        if (profile.Paths.Count == 0)
        {
            builder.AppendLine(Localizer.Get("ProfileTooltipNoDisplays"));
            return builder.ToString().TrimEnd();
        }

        for (var i = 0; i < profile.Paths.Count; i++)
        {
            var path = profile.Paths[i];
            var sourceMode = FindMode(profile, path.SourceModeIndex, path.SourceId, DisplayConfigNative.ModeInfoTypeSource);
            var targetMode = FindMode(profile, path.TargetModeIndex, path.TargetId, DisplayConfigNative.ModeInfoTypeTarget);
            var monitor = targetMode?.Monitor;

            var displayName = !string.IsNullOrWhiteSpace(monitor?.FriendlyName)
                ? monitor!.FriendlyName
                : !string.IsNullOrWhiteSpace(monitor?.DevicePath)
                    ? monitor!.DevicePath
                    : Localizer.Format("ProfileTooltipDisplayN", i + 1);

            var connector = OutputTechnologyName(path.OutputTechnology);
            builder.AppendLine(Localizer.Format("ProfileTooltipDisplayTitle", displayName, connector));

            var width = sourceMode?.Source?.Width ?? targetMode?.Target?.ActiveWidth ?? 0;
            var height = sourceMode?.Source?.Height ?? targetMode?.Target?.ActiveHeight ?? 0;
            var refresh = targetMode?.Target is not null
                ? FormatRefresh(targetMode.Target.VSyncNumerator, targetMode.Target.VSyncDenominator)
                : FormatRefresh(path.RefreshNumerator, path.RefreshDenominator);
            var position = sourceMode?.Source is not null
                ? Localizer.Format("ProfileTooltipPosition", sourceMode.Source.PositionX, sourceMode.Source.PositionY)
                : Localizer.Format("ProfileTooltipPosition", 0, 0);

            var primary = sourceMode?.Source is { PositionX: 0, PositionY: 0 };
            var modeLine = Localizer.Format("ProfileTooltipMode", width, height, refresh);
            builder.AppendLine(primary
                ? $"  {modeLine}, {position}, {Localizer.Get("ProfileTooltipPrimary")}"
                : $"  {modeLine}, {position}");

            var tech = new List<string>();
            if (sourceMode?.Source is not null)
            {
                tech.Add(Localizer.Format("ProfileTooltipPixelFormat", PixelFormatName(sourceMode.Source.PixelFormat)));
            }

            if (targetMode?.Target is not null)
            {
                tech.Add(Localizer.Format(
                    "ProfileTooltipPixelClock",
                    ((double)targetMode.Target.PixelRate / 1_000_000).ToString("0.##", Localizer.Instance.Culture)));
            }

            if (monitor is not null && (monitor.EdidManufactureId != 0 || monitor.EdidProductCodeId != 0))
            {
                tech.Add(Localizer.Format(
                    "ProfileTooltipEdid",
                    $"{monitor.EdidManufactureId:X4}:{monitor.EdidProductCodeId:X4}"));
            }

            if (monitor is { HdrSupported: true, HdrEnabled: not null })
            {
                var hdrState = monitor.HdrEnabled.Value
                    ? Localizer.Get("Enabled")
                    : Localizer.Get("Disabled");
                var hdrKey = monitor.HdrLegacy == true
                    ? "ProfileTooltipAdvancedColor"
                    : "ProfileTooltipHdr";
                tech.Add(Localizer.Format(hdrKey, hdrState));
            }

            if (tech.Count > 0)
            {
                builder.AppendLine("  " + string.Join(", ", tech));
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static DisplayModeModel? FindMode(
        DisplayProfileFile profile,
        uint index,
        uint id,
        uint infoType)
    {
        if (index < profile.Modes.Count)
        {
            var byIndex = profile.Modes[(int)index];
            if (byIndex.InfoType == infoType)
            {
                return byIndex;
            }
        }

        return profile.Modes.FirstOrDefault(mode => mode.InfoType == infoType && mode.Id == id);
    }

    private static string FormatRefresh(uint numerator, uint denominator)
    {
        if (denominator == 0)
        {
            return "?";
        }

        var value = (double)numerator / denominator;
        return value.ToString("0.##", Localizer.Instance.Culture);
    }

    private static string OutputTechnologyName(uint technology) => technology switch
    {
        0 => "HD15",
        1 => "S-Video",
        2 => "Composite",
        3 => "Component",
        4 => "DVI",
        5 => "HDMI",
        6 => "LVDS",
        8 => "D-Jpn",
        9 => "SDI",
        10 => "DisplayPort",
        11 => "DisplayPort",
        12 => "UDI",
        13 => "UDI",
        14 => "SDTV",
        15 => "Miracast",
        16 => "Indirect",
        17 => "Indirect",
        0x80000000 => "Internal",
        _ => "Other",
    };

    private static string PixelFormatName(uint format) => format switch
    {
        1 => "8 bpp",
        2 => "16 bpp",
        3 => "24 bpp",
        4 => "32 bpp",
        5 => "Non-GDI",
        _ => format.ToString(),
    };
}
