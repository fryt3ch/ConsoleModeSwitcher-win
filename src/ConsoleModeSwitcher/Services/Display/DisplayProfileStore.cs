using System.Text;
using System.Text.Json;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Services;

public static class DisplayProfileStore
{
    private static readonly object CacheGate = new();
    private static readonly object IndexGate = new();
    private static readonly Dictionary<string, (DateTime MtimeUtc, string Summary)> SummaryCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static List<ProfileEntry>? _entries;
    private static Dictionary<string, ProfileEntry>? _byId;
    private static Dictionary<string, string>? _nameToId;
    private static Dictionary<string, DateTime>? _entryStamps;
    private static string? _summaryLanguage;

    private sealed record ProfileEntry(string Id, string Name, string Path);

    public static void EnsureDirectory() => Directory.CreateDirectory(AppPaths.ProfilesDir);

    public static bool EnsureDesktopProfile(AppSettings settings)
    {
        EnsureDirectory();
        var changed = false;

        if (GetEntries().Count == 0)
        {
            if (TryCreateFromCurrent("Desktop", out _, out var createError))
            {
                AppLogger.Info("Created default 'Desktop' display profile.");
            }
            else
            {
                AppLogger.Warn($"Failed to create default 'Desktop' display profile: {createError}");
            }
        }

        ProfileEntry? desktop = null;
        if (TryResolve(settings.DesktopMode, out var resolved))
        {
            desktop = resolved;
        }

        if (desktop is null)
        {
            desktop = GetEntries().FirstOrDefault(entry =>
                string.Equals(entry.Name, "Desktop", StringComparison.OrdinalIgnoreCase));

            if (desktop is null && TryCreateFromCurrent("Desktop", out var createdId, out _))
            {
                desktop = ResolveEntry(createdId);
            }
        }

        if (desktop is not null &&
            !string.Equals(settings.DesktopMode, desktop.Id, StringComparison.OrdinalIgnoreCase))
        {
            settings.DesktopMode = desktop.Id;
            changed = true;
            AppLogger.Info($"Desktop profile was missing or referenced by name; DesktopMode set to '{desktop.Name}'.");
        }

        return changed;
    }

    public static bool NormalizeSettingsReferences(AppSettings settings)
    {
        var changed = false;

        var consoleId = ResolveId(settings.ConsoleMode);
        if (consoleId is not null &&
            !string.Equals(settings.ConsoleMode, consoleId, StringComparison.OrdinalIgnoreCase))
        {
            settings.ConsoleMode = consoleId;
            changed = true;
        }

        var desktopId = ResolveId(settings.DesktopMode);
        if (desktopId is not null &&
            !string.Equals(settings.DesktopMode, desktopId, StringComparison.OrdinalIgnoreCase))
        {
            settings.DesktopMode = desktopId;
            changed = true;
        }

        if (settings.GameProfiles is not null)
        {
            foreach (var key in settings.GameProfiles.Keys.ToList())
            {
                var value = settings.GameProfiles[key];
                var id = ResolveId(value);
                if (id is not null && !string.Equals(value, id, StringComparison.OrdinalIgnoreCase))
                {
                    settings.GameProfiles[key] = id;
                    changed = true;
                }
            }
        }

        return changed;
    }

    public static IReadOnlyList<string> ListProfileNames()
    {
        return GetEntries()
            .Select(entry => entry.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string? ResolveId(string? reference)
    {
        return TryResolve(reference, out var entry) ? entry.Id : null;
    }

    public static string? GetDisplayName(string? reference)
    {
        if (TryResolve(reference, out var entry))
        {
            return entry.Name;
        }

        return string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
    }

    public static bool Exists(string? name) => TryResolve(name, out _);

    public static bool TryCreateFromCurrent(string? rawName, out string? errorKey) =>
        TryCreateFromCurrent(rawName, out _, out errorKey);

    public static bool TryCreateFromCurrent(string? rawName, out string? createdId, out string? errorKey)
    {
        createdId = null;
        errorKey = null;

        if (!TryNormalizeName(rawName, out var name, out errorKey))
        {
            return false;
        }

        if (NameExists(name, null))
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

            string id;
            do
            {
                id = Guid.NewGuid().ToString("N");
            }
            while (File.Exists(GetPath(id)));

            profile.Name = name;
            profile.CreatedUtc = DateTime.UtcNow;
            WriteProfileFile(GetPath(id), profile);
            InvalidateSummaryCache();
            createdId = id;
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

        if (!TryResolve(name, out var entry) ||
            !TryReadFile(entry.Path, out var profile, out errorKey) ||
            profile is null)
        {
            if (!TryResolve(name, out _))
            {
                errorKey = "ProfileNotFound";
            }

            return false;
        }

        if (!DisplayProfileService.TryApply(profile, out var error))
        {
            AppLogger.Warn($"Failed to apply display profile '{entry.Name}': {error}");
            errorKey = "ProfileApplyFailed";
            return false;
        }

        AppLogger.Info($"Applied display profile '{entry.Name}'.");
        return true;
    }

    public static bool TryRename(string reference, string? rawNewName, out string? errorKey)
    {
        errorKey = null;

        if (!TryNormalizeName(rawNewName, out var newName, out errorKey))
        {
            return false;
        }

        if (!TryResolve(reference, out var entry))
        {
            errorKey = "ProfileNotFound";
            return false;
        }

        if (NameExists(newName, entry.Id))
        {
            errorKey = "ProfileExists";
            return false;
        }

        try
        {
            if (!TryReadFile(entry.Path, out var profile, out errorKey) || profile is null)
            {
                return false;
            }

            profile.Name = newName;
            WriteProfileFile(entry.Path, profile);
            InvalidateSummaryCache();
            AppLogger.Info($"Renamed display profile '{entry.Name}' to '{newName}'.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to rename display profile '{entry.Name}'", ex);
            errorKey = "ProfileRenameFailed";
            return false;
        }
    }

    public static bool TryDelete(string reference, out string? errorKey)
    {
        errorKey = null;

        if (!TryResolve(reference, out var entry))
        {
            errorKey = "ProfileNotFound";
            return false;
        }

        try
        {
            File.Delete(entry.Path);
            InvalidateSummaryCache();
            AppLogger.Info($"Deleted display profile '{entry.Name}'.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to delete display profile '{entry.Name}'", ex);
            errorKey = "ProfileDeleteFailed";
            return false;
        }
    }

    public static IReadOnlyList<ProfileListItem> GetProfileItems()
    {
        EnsureSummaryLanguage();

        var items = new List<ProfileListItem>();

        foreach (var entry in GetEntries().OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new ProfileListItem(entry.Id, entry.Name, GetCachedSummary(entry.Path)));
        }

        return items;
    }

    public static string GetProfileSummary(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        if (!TryResolve(name, out var entry))
        {
            return Localizer.Format("ProfileNotFound", name.Trim());
        }

        EnsureSummaryLanguage();
        return GetCachedSummary(entry.Path);
    }

    public static void InvalidateSummaryCache()
    {
        lock (CacheGate)
        {
            SummaryCache.Clear();
            _summaryLanguage = null;
        }

        InvalidateIndex();
    }

    private static string GetCachedSummary(string file)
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
                ? FormatSummary(profile)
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

    private static IReadOnlyList<ProfileEntry> GetEntries()
    {
        EnsureDirectory();

        List<string> files;

        try
        {
            files = Directory
                .EnumerateFiles(AppPaths.ProfilesDir, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate display profiles", ex);
            return Array.Empty<ProfileEntry>();
        }

        lock (IndexGate)
        {
            if (_entries is not null &&
                _entryStamps is not null &&
                files.Count == _entryStamps.Count &&
                files.All(file =>
                    _entryStamps.TryGetValue(file, out var stamp) &&
                    stamp == File.GetLastWriteTimeUtc(file)))
            {
                return _entries;
            }

            var entries = new List<ProfileEntry>(files.Count);
            var stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, ProfileEntry>(StringComparer.OrdinalIgnoreCase);
            var nameToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var name = TryReadFile(file, out var profile, out _) &&
                           !string.IsNullOrWhiteSpace(profile?.Name)
                    ? profile!.Name.Trim()
                    : id;

                var entry = new ProfileEntry(id, name, file);
                entries.Add(entry);
                stamps[file] = File.GetLastWriteTimeUtc(file);
                byId[id] = entry;
                nameToId.TryAdd(name, id);
            }

            _entries = entries;
            _entryStamps = stamps;
            _byId = byId;
            _nameToId = nameToId;
            return entries;
        }
    }

    private static bool TryResolve(string? reference, out ProfileEntry entry)
    {
        entry = null!;

        if (string.IsNullOrWhiteSpace(reference))
        {
            return false;
        }

        var value = reference.Trim();
        GetEntries();

        lock (IndexGate)
        {
            if (_byId is not null && _byId.TryGetValue(value, out entry!))
            {
                return true;
            }

            if (_nameToId is not null &&
                _nameToId.TryGetValue(value, out var id) &&
                _byId is not null &&
                _byId.TryGetValue(id, out entry!))
            {
                return true;
            }
        }

        return false;
    }

    private static ProfileEntry? ResolveEntry(string? reference) =>
        TryResolve(reference, out var entry) ? entry : null;

    private static bool NameExists(string name, string? excludeId)
    {
        return GetEntries().Any(entry =>
            !string.Equals(entry.Id, excludeId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static void InvalidateIndex()
    {
        lock (IndexGate)
        {
            _entries = null;
            _byId = null;
            _nameToId = null;
            _entryStamps = null;
        }
    }

    private static void WriteProfileFile(string path, DisplayProfileFile profile)
    {
        var json = JsonSerializer.Serialize(profile, AppJsonContext.Default.DisplayProfileFile);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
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
            name.Any(char.IsControl))
        {
            errorKey = "ProfileNameInvalid";
            return false;
        }

        return true;
    }

    private static string GetPath(string name) =>
        Path.Combine(AppPaths.ProfilesDir, name + ".json");

    private static string FormatSummary(DisplayProfileFile profile)
    {
        var builder = new StringBuilder();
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
