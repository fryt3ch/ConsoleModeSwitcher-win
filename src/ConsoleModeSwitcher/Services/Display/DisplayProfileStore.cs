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

    private static readonly object DesktopWriteGate = new();
    private static FileStream? _desktopLock;

    private sealed record ProfileEntry(string Id, string Name, string Path);

    public const string DesktopProfileId = "Desktop";

    public static void EnsureDirectory() => Directory.CreateDirectory(AppPaths.ProfilesDir);

    public static bool EnsureDesktopProfile(AppSettings settings)
    {
        EnsureDirectory();
        var changed = false;
        var desktopPath = GetPath(DesktopProfileId);

        if (!File.Exists(desktopPath))
        {
            if (!TryMigrateLegacyDesktop(settings))
            {
                if (DisplayProfileService.TryCapture(out var profile, out var error) && profile is not null)
                {
                    profile.Name = "Desktop";
                    profile.CreatedUtc = DateTime.UtcNow;
                    WriteDesktopProfile(profile);
                    AppLogger.Info("Created default 'Desktop' display profile.");
                }
                else
                {
                    AppLogger.Warn($"Failed to create default 'Desktop' display profile: {error}");
                }
            }

            changed = true;
        }

        if (!string.Equals(settings.DesktopMode, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            settings.DesktopMode = DesktopProfileId;
            changed = true;
        }

        return changed;
    }

    public static bool RefreshDesktopProfile(AppSettings settings, out DisplayProfileFile? profile)
    {
        profile = null;
        EnsureDirectory();

        var path = GetPath(DesktopProfileId);

        if (!DisplayProfileService.TryCapture(out var current, out var error) || current is null)
        {
            AppLogger.Warn($"Failed to capture current display configuration for Desktop profile: {error}");

            if (File.Exists(path) && TryReadFile(path, out var saved, out _) && saved is not null)
            {
                profile = saved;
            }

            return false;
        }

        if (File.Exists(path) && TryReadFile(path, out var existing, out _) && existing is not null)
        {
            if (AreEquivalent(existing, current))
            {
                AppLogger.Info("Desktop profile is already up to date.");
                EnsureDesktopReference(settings);
                profile = current;
                return true;
            }

            current.Name = string.IsNullOrWhiteSpace(existing.Name) ? "Desktop" : existing.Name;
        }
        else
        {
            current.Name = "Desktop";
        }

        current.CreatedUtc = DateTime.UtcNow;
        WriteDesktopProfile(current);
        EnsureDesktopReference(settings);
        profile = current;
        AppLogger.Info("Updated Desktop profile from the current display configuration.");
        return true;
    }

    public static bool TryRestoreDesktopProfile(DisplayProfileFile profile, out string? error)
    {
        error = null;

        try
        {
            WriteDesktopProfile(profile);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to restore Desktop profile file", ex);
            error = "ProfileSaveFailed";
            return false;
        }

        return TryApply(DesktopProfileId, out error);
    }

    public static bool ApplyDesktopIfNeeded(out string? error)
    {
        error = null;

        if (!Exists(DesktopProfileId))
        {
            error = "ProfileNotFound";
            return false;
        }

        if (DisplayProfileService.TryCapture(out var current, out _) &&
            current is not null &&
            TryReadFile(GetPath(DesktopProfileId), out var saved, out _) &&
            saved is not null &&
            AreEquivalent(saved, current))
        {
            AppLogger.Info("Current display layout already matches the Desktop profile.");
            return true;
        }

        return TryApply(DesktopProfileId, out error);
    }

    public static void LockDesktopProfile()
    {
        lock (DesktopWriteGate)
        {
            if (_desktopLock is not null)
            {
                return;
            }

            var path = GetPath(DesktopProfileId);
            if (!File.Exists(path))
            {
                return;
            }

            try
            {
                _desktopLock = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                AppLogger.Info("Desktop profile is locked.");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to lock Desktop profile: {ex.Message}");
            }
        }
    }

    public static void UnlockDesktopProfile()
    {
        lock (DesktopWriteGate)
        {
            _desktopLock?.Dispose();
            _desktopLock = null;
        }
    }

    private static bool TryMigrateLegacyDesktop(AppSettings settings)
    {
        var legacy = GetEntries().FirstOrDefault(entry =>
            !string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Name, "Desktop", StringComparison.OrdinalIgnoreCase));

        if (legacy is null)
        {
            return false;
        }

        if (!TryReadFile(legacy.Path, out var profile, out _) || profile is null)
        {
            return false;
        }

        profile.Name = "Desktop";
        profile.CreatedUtc = DateTime.UtcNow;
        WriteDesktopProfile(profile);

        RemapProfileReferences(settings, legacy.Id, DesktopProfileId);

        try
        {
            File.Delete(legacy.Path);
            InvalidateSummaryCache();
            AppLogger.Info($"Migrated legacy 'Desktop' profile to '{DesktopProfileId}.json'.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to remove legacy 'Desktop' profile '{legacy.Path}': {ex.Message}");
        }

        return true;
    }

    private static void RemapProfileReferences(AppSettings settings, string oldId, string newId)
    {
        if (string.Equals(settings.DesktopMode, oldId, StringComparison.OrdinalIgnoreCase))
        {
            settings.DesktopMode = newId;
        }

        if (string.Equals(settings.ConsoleMode, oldId, StringComparison.OrdinalIgnoreCase))
        {
            settings.ConsoleMode = newId;
        }

        if (settings.GameProfiles is null)
        {
            return;
        }

        foreach (var key in settings.GameProfiles.Keys.ToList())
        {
            if (string.Equals(settings.GameProfiles[key], oldId, StringComparison.OrdinalIgnoreCase))
            {
                settings.GameProfiles[key] = newId;
            }
        }
    }

    private static void EnsureDesktopReference(AppSettings settings)
    {
        if (!string.Equals(settings.DesktopMode, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            settings.DesktopMode = DesktopProfileId;
        }
    }

    private static bool AreEquivalent(DisplayProfileFile left, DisplayProfileFile right)
    {
        return string.Equals(
            SerializeComparable(left),
            SerializeComparable(right),
            StringComparison.Ordinal);
    }

    private static string SerializeComparable(DisplayProfileFile profile)
    {
        var copy = new DisplayProfileFile
        {
            Version = profile.Version,
            Name = string.Empty,
            CreatedUtc = default,
            Paths = profile.Paths,
            Modes = profile.Modes,
        };

        return JsonSerializer.Serialize(copy, AppJsonContext.Default.DisplayProfileFile);
    }

    private static void WriteDesktopProfile(DisplayProfileFile profile)
    {
        lock (DesktopWriteGate)
        {
            var hadLock = _desktopLock is not null;

            if (hadLock)
            {
                _desktopLock!.Dispose();
                _desktopLock = null;
            }

            try
            {
                WriteProfileFile(GetPath(DesktopProfileId), profile);
                InvalidateSummaryCache();
            }
            finally
            {
                if (hadLock)
                {
                    ReacquireDesktopLock();
                }
            }
        }
    }

    private static void ReacquireDesktopLock()
    {
        try
        {
            _desktopLock = new FileStream(
                GetPath(DesktopProfileId),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
        }
        catch (Exception ex)
        {
            _desktopLock = null;
            AppLogger.Warn($"Failed to re-lock Desktop profile: {ex.Message}");
        }
    }

    public static bool NormalizeSettingsReferences(AppSettings settings)
    {
        var changed = false;

        var consoleId = ResolveId(settings.ConsoleMode);
        if (consoleId is not null &&
            string.Equals(consoleId, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            settings.ConsoleMode = string.Empty;
            changed = true;
        }
        else if (consoleId is not null &&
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
            .Where(entry => !string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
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

    public static bool TrySave(
        string? editingId,
        string? rawName,
        MonitorProfileFile draft,
        out string? savedId,
        out string? errorKey)
    {
        savedId = null;
        errorKey = null;

        if (!TryNormalizeName(rawName, out var name, out errorKey))
        {
            return false;
        }

        if (string.Equals(name, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            errorKey = "ProfileNameReserved";
            return false;
        }

        var resolvedEditing = string.IsNullOrWhiteSpace(editingId) ? null : ResolveId(editingId);
        if (string.Equals(resolvedEditing, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            errorKey = "ProfileManagedByApp";
            return false;
        }

        if (NameExists(name, resolvedEditing))
        {
            errorKey = "ProfileExists";
            return false;
        }

        NormalizeMonitorProfile(draft);

        if (draft.Monitors.Count == 0 || !draft.Monitors.Any(monitor => monitor.Enabled))
        {
            errorKey = "NoEnabledDisplays";
            return false;
        }

        try
        {
            EnsureDirectory();

            string id;
            if (resolvedEditing is not null)
            {
                id = resolvedEditing;
            }
            else
            {
                do
                {
                    id = Guid.NewGuid().ToString("N");
                }
                while (File.Exists(GetPath(id)));
            }

            draft.Name = name;
            if (draft.CreatedUtc == default)
            {
                draft.CreatedUtc = DateTime.UtcNow;
            }

            WriteMonitorProfileFile(GetPath(id), draft);
            InvalidateSummaryCache();
            savedId = id;
            AppLogger.Info($"Saved display profile '{name}'.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save display profile '{name}'", ex);
            errorKey = "ProfileSaveFailed";
            return false;
        }
    }

    public static bool TryGetMonitorProfile(string? reference, out MonitorProfileFile? profile)
    {
        profile = null;

        if (!TryResolve(reference, out var entry) ||
            string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return TryReadMonitorFile(entry.Path, out profile, out _) && profile is not null;
    }

    public static bool TryApply(string name, out string? errorKey)
    {
        errorKey = null;

        if (!TryResolve(name, out var entry))
        {
            errorKey = "ProfileNotFound";
            return false;
        }

        if (string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadFile(entry.Path, out var desktopProfile, out errorKey) || desktopProfile is null)
            {
                return false;
            }

            if (!DisplayProfileService.TryApply(desktopProfile, out var desktopError))
            {
                AppLogger.Warn($"Failed to apply display profile '{entry.Name}': {desktopError}");
                errorKey = "ProfileApplyFailed";
                return false;
            }

            AppLogger.Info($"Applied display profile '{entry.Name}'.");
            return true;
        }

        if (!TryReadMonitorFile(entry.Path, out var profile, out errorKey) || profile is null)
        {
            return false;
        }

        if (!TryApplyMonitorProfile(profile, out errorKey))
        {
            return false;
        }

        AppLogger.Info($"Applied display profile '{entry.Name}'.");
        return true;
    }

    public static bool TryApplyDraft(MonitorProfileFile profile, out string? errorKey)
    {
        errorKey = null;

        if (!TryApplyMonitorProfile(profile, out errorKey))
        {
            return false;
        }

        AppLogger.Info($"Applied display profile '{profile.Name}'.");
        return true;
    }

    private static bool TryApplyMonitorProfile(MonitorProfileFile profile, out string? errorKey)
    {
        errorKey = null;

        if (!MonitorDisplayService.TryApply(profile, out var error))
        {
            AppLogger.Warn($"Failed to apply display profile '{profile.Name}': {error}");
            errorKey = error == "MonitorNotConnected" ? "MonitorNotConnected" : "ProfileApplyFailed";
            return false;
        }

        AudioSwitchService.ApplyProfile(profile.AudioDevice, profile.AudioBlacklist);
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

        if (string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
        {
            errorKey = "ProfileManagedByApp";
            return false;
        }

        if (NameExists(newName, entry.Id))
        {
            errorKey = "ProfileExists";
            return false;
        }

        try
        {
            if (TryReadMonitorFile(entry.Path, out var monitorProfile, out _) &&
                monitorProfile is { Monitors.Count: > 0 })
            {
                monitorProfile.Name = newName;
                WriteMonitorProfileFile(entry.Path, monitorProfile);
            }
            else
            {
                if (!TryReadFile(entry.Path, out var profile, out errorKey) || profile is null)
                {
                    return false;
                }

                profile.Name = newName;
                WriteProfileFile(entry.Path, profile);
            }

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

        foreach (var entry in GetEntries()
                     .Where(entry => !string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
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

            string summary;
            if (TryReadMonitorFile(file, out var monitorProfile, out _) &&
                monitorProfile is { Monitors.Count: > 0 })
            {
                summary = FormatMonitorSummary(monitorProfile);
            }
            else if (TryReadFile(file, out var profile, out _) && profile is not null)
            {
                summary = FormatSummary(profile);
            }
            else
            {
                summary = Localizer.Get("ProfileTooltipReadError");
            }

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

                var name = TryReadName(file) ?? id;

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

    private static void WriteMonitorProfileFile(string path, MonitorProfileFile profile)
    {
        var json = JsonSerializer.Serialize(profile, AppJsonContext.Default.MonitorProfileFile);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }

    private static bool TryReadMonitorFile(string path, out MonitorProfileFile? profile, out string? errorKey)
    {
        profile = null;
        errorKey = null;

        try
        {
            var json = File.ReadAllText(path);
            var isCurrent = false;

            using (var document = JsonDocument.Parse(json))
            {
                isCurrent = document.RootElement.TryGetProperty("monitors", out var monitors) &&
                            monitors.ValueKind == JsonValueKind.Array;
            }

            if (isCurrent)
            {
                profile = JsonSerializer.Deserialize(json, AppJsonContext.Default.MonitorProfileFile);
            }
            else
            {
                var legacy = JsonSerializer.Deserialize(json, AppJsonContext.Default.LegacyMonitorProfileFile);
                if (legacy is not null)
                {
                    profile = new MonitorProfileFile
                    {
                        Version = 3,
                        Name = legacy.Name,
                        CreatedUtc = legacy.CreatedUtc,
                        AudioDevice = legacy.AudioDevice,
                        AudioBlacklist = legacy.AudioBlacklist ?? new List<AudioEndpointRef>(),
                    };

                    if (legacy.Width >= 640 && legacy.Height >= 480 && legacy.RefreshHz > 0)
                    {
                        profile.Monitors.Add(new MonitorConfigFile
                        {
                            Monitor = legacy.Monitor,
                            Width = legacy.Width,
                            Height = legacy.Height,
                            RefreshHz = legacy.RefreshHz,
                            X = 0,
                            Y = 0,
                            Primary = true,
                            Enabled = true,
                            HdrEnabled = legacy.HdrEnabled,
                        });
                    }
                }
            }

            if (profile is null)
            {
                errorKey = "ProfileReadFailed";
                return false;
            }

            NormalizeMonitorProfile(profile);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read display profile '{path}'", ex);
            errorKey = "ProfileReadFailed";
            return false;
        }
    }

    private static void NormalizeMonitorProfile(MonitorProfileFile profile)
    {
        profile.Monitors ??= new List<MonitorConfigFile>();
        if (profile.Monitors.Count == 0)
        {
            return;
        }

        var enabled = profile.Monitors.Where(monitor => monitor.Enabled).ToList();
        var primary = profile.Monitors.FirstOrDefault(monitor => monitor.Primary && monitor.Enabled) ??
                      enabled.FirstOrDefault() ??
                      profile.Monitors[0];

        var offsetX = primary.X;
        var offsetY = primary.Y;

        foreach (var monitor in profile.Monitors)
        {
            monitor.Primary = ReferenceEquals(monitor, primary);
            monitor.X -= offsetX;
            monitor.Y -= offsetY;
        }
    }

    private static string? TryReadName(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("name", out var name) &&
                name.ValueKind == JsonValueKind.String)
            {
                var value = name.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read display profile name '{path}'", ex);
        }

        return null;
    }

    private static bool IsLegacyFile(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("paths", out var paths) &&
                   paths.ValueKind == JsonValueKind.Array &&
                   paths.GetArrayLength() > 0;
        }
        catch
        {
            return false;
        }
    }

    public static int MigrateLegacyProfiles()
    {
        EnsureDirectory();
        var migrated = 0;

        foreach (var entry in GetEntries())
        {
            if (string.Equals(entry.Id, DesktopProfileId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsLegacyFile(entry.Path))
            {
                if (!TryReadFile(entry.Path, out var legacy, out _) || legacy is null)
                {
                    continue;
                }

                var converted = TryConvertLegacy(legacy);
                if (converted is null)
                {
                    AppLogger.Warn($"Could not migrate legacy display profile '{entry.Name}'.");
                    continue;
                }

                try
                {
                    BackupLegacy(entry.Path);
                    converted.Name = entry.Name;
                    converted.CreatedUtc = legacy.CreatedUtc;
                    WriteMonitorProfileFile(entry.Path, converted);
                    migrated++;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Failed to migrate legacy display profile '{entry.Name}'", ex);
                }

                continue;
            }

            if (IsVersionTwoFile(entry.Path))
            {
                try
                {
                    if (TryReadMonitorFile(entry.Path, out var profile, out _) &&
                        profile is { Monitors.Count: > 0 })
                    {
                        profile.Name = entry.Name;
                        WriteMonitorProfileFile(entry.Path, profile);
                        migrated++;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Failed to upgrade display profile '{entry.Name}'", ex);
                }
            }
        }

        if (migrated > 0)
        {
            InvalidateSummaryCache();
            AppLogger.Info($"Migrated {migrated} display profile(s) to the multi-display format.");
        }

        return migrated;
    }

    private static bool IsVersionTwoFile(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return !document.RootElement.TryGetProperty("monitors", out _) &&
                   document.RootElement.TryGetProperty("monitor", out _);
        }
        catch
        {
            return false;
        }
    }

    private static MonitorProfileFile? TryConvertLegacy(DisplayProfileFile legacy)
    {
        if (legacy.Paths.Count == 0)
        {
            return null;
        }

        var configs = new List<MonitorConfigFile>();

        foreach (var path in legacy.Paths)
        {
            if (!path.TargetAvailable)
            {
                continue;
            }

            var sourceMode = FindMode(
                legacy,
                path.SourceModeIndex,
                path.SourceId,
                DisplayConfigNative.ModeInfoTypeSource);
            var targetMode = FindMode(
                legacy,
                path.TargetModeIndex,
                path.TargetId,
                DisplayConfigNative.ModeInfoTypeTarget);

            var width = sourceMode?.Source?.Width ?? targetMode?.Target?.ActiveWidth ?? 0;
            var height = sourceMode?.Source?.Height ?? targetMode?.Target?.ActiveHeight ?? 0;

            uint refresh;
            if (targetMode?.Target is { VSyncDenominator: > 0 } target)
            {
                refresh = (uint)Math.Round(
                    (double)target.VSyncNumerator / target.VSyncDenominator);
            }
            else if (path.RefreshDenominator != 0)
            {
                refresh = (uint)Math.Round((double)path.RefreshNumerator / path.RefreshDenominator);
            }
            else
            {
                refresh = 0;
            }

            if (width < 640 || height < 480 || refresh == 0)
            {
                continue;
            }

            var monitor = targetMode?.Monitor ?? new DisplayMonitorModel();
            var position = sourceMode?.Source;
            var isPrimary = position is { PositionX: 0, PositionY: 0 };

            configs.Add(new MonitorConfigFile
            {
                Monitor = monitor,
                Width = width,
                Height = height,
                RefreshHz = refresh,
                X = position?.PositionX ?? 0,
                Y = position?.PositionY ?? 0,
                Primary = isPrimary,
                Enabled = true,
                HdrEnabled = monitor.HdrSupported == true ? monitor.HdrEnabled : null,
            });
        }

        if (configs.Count == 0)
        {
            return null;
        }

        var profile = new MonitorProfileFile
        {
            Version = 3,
            Monitors = configs,
        };

        NormalizeMonitorProfile(profile);
        return profile;
    }

    private static void BackupLegacy(string path)
    {
        var backupDir = Path.Combine(AppPaths.ProfilesDir, "legacy-backup");
        Directory.CreateDirectory(backupDir);
        var destination = Path.Combine(backupDir, Path.GetFileName(path));
        File.Copy(path, destination, overwrite: true);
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

    private static string FormatMonitorSummary(MonitorProfileFile profile)
    {
        var builder = new StringBuilder();
        var monitors = profile.Monitors ?? new List<MonitorConfigFile>();
        var enabledCount = monitors.Count(monitor => monitor.Enabled);

        builder.AppendLine(Localizer.Format("ProfileTooltipDisplays", enabledCount));

        foreach (var config in monitors)
        {
            var displayName = !string.IsNullOrWhiteSpace(config.Monitor.FriendlyName)
                ? config.Monitor.FriendlyName
                : !string.IsNullOrWhiteSpace(config.Monitor.DevicePath)
                    ? config.Monitor.DevicePath
                    : Localizer.Get("MonitorLabel");

            var connector = OutputTechnologyName(config.Monitor.OutputTechnology);
            var title = string.IsNullOrWhiteSpace(connector)
                ? displayName
                : Localizer.Format("ProfileTooltipDisplayTitle", displayName, connector);

            if (!config.Enabled)
            {
                builder.AppendLine($"{title} — {Localizer.Get("Disabled")}");
                continue;
            }

            builder.AppendLine(title);
            var modeLine = Localizer.Format(
                "ProfileTooltipMode",
                config.Width,
                config.Height,
                config.RefreshHz.ToString("0.##", Localizer.Instance.Culture));
            var position = Localizer.Format("ProfileTooltipPosition", config.X, config.Y);
            builder.AppendLine(config.Primary
                ? $"  {modeLine}, {position}, {Localizer.Get("ProfileTooltipPrimary")}"
                : $"  {modeLine}, {position}");

            if (config.Monitor.HdrSupported == true && config.HdrEnabled.HasValue)
            {
                var hdrState = config.HdrEnabled.Value
                    ? Localizer.Get("Enabled")
                    : Localizer.Get("Disabled");
                var hdrKey = config.Monitor.HdrLegacy == true
                    ? "ProfileTooltipAdvancedColor"
                    : "ProfileTooltipHdr";
                builder.AppendLine("  " + Localizer.Format(hdrKey, hdrState));
            }
        }

        var audioName = string.IsNullOrWhiteSpace(profile.AudioDevice?.Name)
            ? profile.AudioDevice?.Id
            : profile.AudioDevice!.Name;
        builder.AppendLine("  " + (string.IsNullOrWhiteSpace(audioName)
            ? Localizer.Get("ProfileTooltipAudioOff")
            : Localizer.Format("ProfileTooltipAudio", audioName)));

        if (profile.AudioBlacklist is { Count: > 0 })
        {
            var blacklist = string.Join(
                ", ",
                profile.AudioBlacklist.Select(device =>
                    string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name));
            builder.AppendLine("  " + Localizer.Format("ProfileTooltipAudioSkip", blacklist));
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
