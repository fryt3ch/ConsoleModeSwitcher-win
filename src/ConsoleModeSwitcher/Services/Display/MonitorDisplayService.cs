using ConsoleModeSwitcher.Models;

namespace ConsoleModeSwitcher.Services;

public static class MonitorDisplayService
{
    private const uint PixelFormat32Bpp = 4;

    public static IReadOnlyList<MonitorOption> GetMonitors()
    {
        if (!DisplayConfigNative.TryQuery(
                DisplayConfigNative.QdcAllPaths,
                out var paths,
                out var modes,
                out var error))
        {
            AppLogger.Warn($"Failed to enumerate monitors: QueryDisplayConfig failed ({error}).");
            return Array.Empty<MonitorOption>();
        }

        var builders = new Dictionary<(uint, uint, uint), MonitorBuilder>();

        foreach (var path in paths)
        {
            if (!path.TargetInfo.TargetAvailable)
            {
                continue;
            }

            var key = (
                path.TargetInfo.AdapterId.LowPart,
                path.TargetInfo.AdapterId.HighPart,
                path.TargetInfo.Id);

            if (!builders.TryGetValue(key, out var builder))
            {
                builder = new MonitorBuilder(path.TargetInfo.AdapterId, path.TargetInfo.Id);
                builders[key] = builder;
            }

            builder.IsActive |= (path.Flags & DisplayConfigNative.PathActive) != 0;

            if (builder.SourceAdapter is null)
            {
                builder.SourceAdapter = path.SourceInfo.AdapterId;
                builder.SourceId = path.SourceInfo.Id;
            }

            if (string.IsNullOrEmpty(builder.GdiName))
            {
                builder.GdiName = DisplayConfigNative.TryGetSourceName(
                    path.SourceInfo.AdapterId,
                    path.SourceInfo.Id);
            }

            if (path.TargetInfo.ModeInfoIdx != DisplayConfigNative.ModeIdxInvalid &&
                path.TargetInfo.ModeInfoIdx < modes.Length)
            {
                var targetMode = modes[(int)path.TargetInfo.ModeInfoIdx];
                if (targetMode.InfoType == DisplayConfigNative.ModeInfoTypeTarget)
                {
                    builder.CurrentWidth = targetMode.TargetMode.TargetVideoSignalInfo.ActiveSize.Cx;
                    builder.CurrentHeight = targetMode.TargetMode.TargetVideoSignalInfo.ActiveSize.Cy;
                }
            }

            if (path.TargetInfo.RefreshRate.Denominator != 0)
            {
                builder.CurrentRefresh = (uint)Math.Round(
                    (double)path.TargetInfo.RefreshRate.Numerator / path.TargetInfo.RefreshRate.Denominator);
            }
        }

        var monitors = new List<MonitorOption>(builders.Count);
        var position = 0;

        foreach (var builder in builders.Values)
        {
            position++;

            var targetName = DisplayConfigNative.TryGetTargetName(builder.AdapterId, builder.TargetId);
            var hdr = DisplayConfigNative.TryGetHdrState(builder.AdapterId, builder.TargetId);

            var identity = new DisplayMonitorModel
            {
                EdidManufactureId = targetName?.EdidManufactureId ?? 0,
                EdidProductCodeId = targetName?.EdidProductCodeId ?? 0,
                DevicePath = targetName?.MonitorDevicePath ?? string.Empty,
                FriendlyName = targetName?.MonitorFriendlyDeviceName ?? string.Empty,
                OutputTechnology = targetName?.OutputTechnology ?? 0,
            };

            if (hdr is not null)
            {
                identity.HdrSupported = hdr.Value.Supported;
                identity.HdrEnabled = hdr.Value.Enabled;
                identity.HdrActive = hdr.Value.Active;
                identity.HdrLegacy = hdr.Value.Legacy;
            }

            var gdiName = DisplayConfigNative.TryFindGdiDeviceForMonitorPath(identity.DevicePath);
            if (string.IsNullOrWhiteSpace(gdiName))
            {
                gdiName = builder.GdiName;
            }

            var modeSet = new HashSet<(uint, uint, uint)>();

            if (!string.IsNullOrWhiteSpace(gdiName) &&
                DisplayConfigNative.TryEnumDisplayModes(gdiName, out var rawModes))
            {
                foreach (var mode in rawModes)
                {
                    modeSet.Add(mode);
                }
            }

            if (builder.CurrentWidth >= 640 &&
                builder.CurrentHeight >= 480 &&
                builder.CurrentRefresh > 0)
            {
                modeSet.Add((builder.CurrentWidth, builder.CurrentHeight, builder.CurrentRefresh));
            }

            if (modeSet.Count == 0 && DisplayConfigNative.TryGetTargetPreferredMode(builder.AdapterId, builder.TargetId) is { } preferred)
            {
                var signal = preferred.TargetMode.TargetVideoSignalInfo;
                var refresh = signal.VSyncFreq.Denominator != 0
                    ? (uint)Math.Round((double)signal.VSyncFreq.Numerator / signal.VSyncFreq.Denominator)
                    : 60;
                modeSet.Add((preferred.Width, preferred.Height, refresh));
            }

            var modeOptions = modeSet
                .Select(mode => new DisplayModeOption
                {
                    Width = mode.Item1,
                    Height = mode.Item2,
                    RefreshHz = mode.Item3,
                })
                .OrderByDescending(mode => mode.Width)
                .ThenByDescending(mode => mode.Height)
                .ThenByDescending(mode => mode.RefreshHz)
                .ToList();

            monitors.Add(new MonitorOption
            {
                AdapterLow = builder.AdapterId.LowPart,
                AdapterHigh = builder.AdapterId.HighPart,
                TargetId = builder.TargetId,
                DisplayName = BuildDisplayName(identity, position),
                Identity = identity,
                HdrSupported = identity.HdrSupported == true,
                IsActive = builder.IsActive,
                Modes = modeOptions,
            });
        }

        return monitors
            .OrderByDescending(monitor => monitor.IsActive)
            .ThenBy(monitor => monitor.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool TryApply(MonitorProfileFile profile, out string? error)
    {
        error = null;

        try
        {
            if (profile.Width < 640 || profile.Height < 480 || profile.RefreshHz == 0)
            {
                error = "DisplayModeUnsupported";
                return false;
            }

            var monitors = GetMonitors();
            var match = monitors.FirstOrDefault(monitor => IsSameMonitor(profile.Monitor, monitor.Identity));
            if (match is null)
            {
                error = "MonitorNotConnected";
                AppLogger.Warn($"Display profile monitor not found: {MonitorDisplayName(profile.Monitor)}.");
                return false;
            }

            if (!DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcAllPaths,
                    out var paths,
                    out var modes,
                    out var queryError))
            {
                error = "ProfileApplyFailed";
                AppLogger.Warn($"Failed to query display paths ({queryError}).");
                return false;
            }

            if (!TryFindTargetPath(
                    paths,
                    match.AdapterLow,
                    match.AdapterHigh,
                    match.TargetId,
                    out var path))
            {
                error = "MonitorNotConnected";
                return false;
            }

            if (!TryApplySingleTarget(path, modes, out var singleError))
            {
                AppLogger.Warn(
                    $"Failed to activate monitor '{match.DisplayName}' directly ({singleError}); retrying with the extended topology.");

                if (!DisplayConfigNative.TrySetTopologyExtend(out var topologyError) ||
                    !DisplayConfigNative.TryQuery(
                        DisplayConfigNative.QdcAllPaths,
                        out var extendedPaths,
                        out var extendedModes,
                        out _) ||
                    !TryFindTargetPath(
                        extendedPaths,
                        match.AdapterLow,
                        match.AdapterHigh,
                        match.TargetId,
                        out var extendedPath) ||
                    !TryApplySingleTarget(extendedPath, extendedModes, out singleError))
                {
                    error = "ProfileApplyFailed";
                    AppLogger.Warn(
                        $"Failed to activate monitor '{match.DisplayName}' ({singleError}, topology {topologyError}).");
                    return false;
                }

                path = extendedPath;
            }

            string? gdiName = null;

            if (DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcOnlyActivePaths,
                    out var activePaths,
                    out _,
                    out _) &&
                TryFindTargetPath(
                    activePaths,
                    match.AdapterLow,
                    match.AdapterHigh,
                    match.TargetId,
                    out var activePath))
            {
                gdiName = DisplayConfigNative.TryGetSourceName(
                    activePath.SourceInfo.AdapterId,
                    activePath.SourceInfo.Id);
            }

            gdiName ??= DisplayConfigNative.TryFindGdiDeviceForMonitorPath(profile.Monitor.DevicePath);

            if (string.IsNullOrWhiteSpace(gdiName))
            {
                error = "MonitorNotConnected";
                AppLogger.Warn($"Failed to resolve the display device for '{match.DisplayName}'.");
                return false;
            }

            if (!DisplayConfigNative.TryChangeDisplayMode(
                    gdiName,
                    profile.Width,
                    profile.Height,
                    profile.RefreshHz,
                    out var changeError))
            {
                error = "DisplayModeUnsupported";
                AppLogger.Warn(
                    $"Failed to set {profile.Width}x{profile.Height}@{profile.RefreshHz} on '{match.DisplayName}' ({changeError}).");
                return false;
            }

            Thread.Sleep(150);

            EnsureOnlyTargetActive(match);

            if (profile.HdrEnabled.HasValue)
            {
                ApplyHdr(match, profile.HdrEnabled.Value);
            }

            AppLogger.Info(
                $"Applied monitor profile '{profile.Name}': {match.DisplayName} {profile.Width}x{profile.Height}@{profile.RefreshHz}.");
            return true;
        }
        catch (Exception ex)
        {
            error = "ProfileApplyFailed";
            AppLogger.Error("Failed to apply monitor profile", ex);
            return false;
        }
    }

    private static bool TryApplySingleTarget(
        DisplayConfigNative.PathInfo path,
        DisplayConfigNative.ModeInfo[] currentModes,
        out string? error)
    {
        error = null;

        DisplayConfigNative.ModeInfo sourceMode;
        DisplayConfigNative.ModeInfo targetMode;

        var hasSourceMode =
            path.SourceInfo.ModeInfoIdx != DisplayConfigNative.ModeIdxInvalid &&
            path.SourceInfo.ModeInfoIdx < currentModes.Length &&
            currentModes[(int)path.SourceInfo.ModeInfoIdx].InfoType == DisplayConfigNative.ModeInfoTypeSource;

        var hasTargetMode =
            path.TargetInfo.ModeInfoIdx != DisplayConfigNative.ModeIdxInvalid &&
            path.TargetInfo.ModeInfoIdx < currentModes.Length &&
            currentModes[(int)path.TargetInfo.ModeInfoIdx].InfoType == DisplayConfigNative.ModeInfoTypeTarget;

        if (hasSourceMode && hasTargetMode)
        {
            sourceMode = currentModes[(int)path.SourceInfo.ModeInfoIdx];
            targetMode = currentModes[(int)path.TargetInfo.ModeInfoIdx];
        }
        else
        {
            var preferred = DisplayConfigNative.TryGetTargetPreferredMode(
                path.TargetInfo.AdapterId,
                path.TargetInfo.Id);

            if (preferred is null)
            {
                error = "preferred mode unavailable";
                return false;
            }

            sourceMode = new DisplayConfigNative.ModeInfo
            {
                InfoType = DisplayConfigNative.ModeInfoTypeSource,
                Id = path.SourceInfo.Id,
                AdapterId = path.SourceInfo.AdapterId,
                SourceMode = new DisplayConfigNative.SourceMode
                {
                    Width = preferred.Value.Width,
                    Height = preferred.Value.Height,
                    PixelFormat = PixelFormat32Bpp,
                    Position = new DisplayConfigNative.PointL { X = 0, Y = 0 },
                },
            };

            targetMode = new DisplayConfigNative.ModeInfo
            {
                InfoType = DisplayConfigNative.ModeInfoTypeTarget,
                Id = path.TargetInfo.Id,
                AdapterId = path.TargetInfo.AdapterId,
                TargetMode = preferred.Value.TargetMode,
            };
        }

        sourceMode.SourceMode.Position = new DisplayConfigNative.PointL { X = 0, Y = 0 };

        path.Flags = DisplayConfigNative.PathActive;
        path.SourceInfo.ModeInfoIdx = 0;
        path.TargetInfo.ModeInfoIdx = 1;
        path.SourceInfo.StatusFlags = DisplayConfigNative.PathActive;
        path.TargetInfo.StatusFlags = DisplayConfigNative.PathActive;

        if (!DisplayConfigNative.TrySet(
                new[] { path },
                new[] { sourceMode, targetMode },
                out var setError))
        {
            error = $"SetDisplayConfig failed ({setError})";
            return false;
        }

        return true;
    }

    private static void EnsureOnlyTargetActive(MonitorOption target)
    {
        if (!DisplayConfigNative.TryQuery(
                DisplayConfigNative.QdcOnlyActivePaths,
                out var paths,
                out var modes,
                out var error))
        {
            AppLogger.Warn($"Failed to verify the display configuration ({error}).");
            return;
        }

        for (var i = 0; i < paths.Length; i++)
        {
            var path = paths[i];
            if (path.TargetInfo.AdapterId.LowPart != target.AdapterLow ||
                path.TargetInfo.AdapterId.HighPart != target.AdapterHigh ||
                path.TargetInfo.Id != target.TargetId)
            {
                continue;
            }

            if (path.SourceInfo.ModeInfoIdx == DisplayConfigNative.ModeIdxInvalid ||
                path.TargetInfo.ModeInfoIdx == DisplayConfigNative.ModeIdxInvalid ||
                path.SourceInfo.ModeInfoIdx >= modes.Length ||
                path.TargetInfo.ModeInfoIdx >= modes.Length)
            {
                return;
            }

            var sourceMode = modes[(int)path.SourceInfo.ModeInfoIdx];
            var targetMode = modes[(int)path.TargetInfo.ModeInfoIdx];
            sourceMode.SourceMode.Position = new DisplayConfigNative.PointL { X = 0, Y = 0 };

            path.Flags = DisplayConfigNative.PathActive;
            path.SourceInfo.ModeInfoIdx = 0;
            path.TargetInfo.ModeInfoIdx = 1;
            path.SourceInfo.StatusFlags = DisplayConfigNative.PathActive;

            DisplayConfigNative.TrySet(new[] { path }, new[] { sourceMode, targetMode }, out _);
            return;
        }
    }

    private static void ApplyHdr(MonitorOption target, bool enabled)
    {
        try
        {
            Thread.Sleep(250);

            var current = DisplayConfigNative.TryGetHdrState(
                new DisplayConfigNative.Luid { LowPart = target.AdapterLow, HighPart = target.AdapterHigh },
                target.TargetId);

            if (current is null)
            {
                AppLogger.Warn($"HDR: state is unavailable for '{target.DisplayName}'.");
                return;
            }

            if (!current.Value.Supported)
            {
                AppLogger.Info($"HDR: not supported on '{target.DisplayName}'.");
                return;
            }

            if (current.Value.Enabled == enabled)
            {
                return;
            }

            if (DisplayConfigNative.TrySetHdrState(
                    new DisplayConfigNative.Luid { LowPart = target.AdapterLow, HighPart = target.AdapterHigh },
                    target.TargetId,
                    enabled,
                    out var error))
            {
                AppLogger.Info($"HDR {(enabled ? "enabled" : "disabled")} on '{target.DisplayName}'.");
            }
            else
            {
                AppLogger.Warn($"Failed to set HDR on '{target.DisplayName}' ({error}).");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to apply HDR state", ex);
        }
    }

    private static bool TryFindTargetPath(
        DisplayConfigNative.PathInfo[] paths,
        uint adapterLow,
        uint adapterHigh,
        uint targetId,
        out DisplayConfigNative.PathInfo path)
    {
        path = default;
        var found = false;

        foreach (var candidate in paths)
        {
            if (candidate.TargetInfo.AdapterId.LowPart != adapterLow ||
                candidate.TargetInfo.AdapterId.HighPart != adapterHigh ||
                candidate.TargetInfo.Id != targetId)
            {
                continue;
            }

            if (!found || (candidate.Flags & DisplayConfigNative.PathActive) != 0)
            {
                path = candidate;
                found = true;
            }

            if ((candidate.Flags & DisplayConfigNative.PathActive) != 0)
            {
                return true;
            }
        }

        return found;
    }

    private static bool IsSameMonitor(DisplayMonitorModel saved, DisplayMonitorModel current)
    {
        if (!string.IsNullOrWhiteSpace(saved.DevicePath) &&
            string.Equals(saved.DevicePath, current.DevicePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (saved.EdidManufactureId != 0 &&
            saved.EdidManufactureId == current.EdidManufactureId &&
            saved.EdidProductCodeId == current.EdidProductCodeId)
        {
            if (string.IsNullOrWhiteSpace(saved.FriendlyName) ||
                string.IsNullOrWhiteSpace(current.FriendlyName) ||
                string.Equals(saved.FriendlyName, current.FriendlyName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return !string.IsNullOrWhiteSpace(saved.FriendlyName) &&
               string.Equals(saved.FriendlyName, current.FriendlyName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSameMonitor(DisplayMonitorModel saved, MonitorOption current) =>
        IsSameMonitor(saved, current.Identity);

    private static string MonitorDisplayName(DisplayMonitorModel monitor) =>
        !string.IsNullOrWhiteSpace(monitor.FriendlyName)
            ? monitor.FriendlyName
            : !string.IsNullOrWhiteSpace(monitor.DevicePath)
                ? monitor.DevicePath
                : "display";

    private static string BuildDisplayName(DisplayMonitorModel identity, int position)
    {
        var friendly = identity.FriendlyName;
        var connector = OutputTechnologyName(identity.OutputTechnology);

        if (!string.IsNullOrWhiteSpace(friendly))
        {
            return string.IsNullOrWhiteSpace(connector) ? friendly : $"{friendly} ({connector})";
        }

        return string.IsNullOrWhiteSpace(connector)
            ? $"Display {position}"
            : $"Display {position} ({connector})";
    }

    private static string OutputTechnologyName(uint technology) => technology switch
    {
        0 => "VGA",
        1 => "S-Video",
        2 => "Composite",
        3 => "Component",
        4 => "DVI",
        5 => "HDMI",
        6 => "LVDS",
        9 => "SDI",
        10 or 11 => "DisplayPort",
        12 or 13 => "UDI",
        15 => "Miracast",
        0x80000000 => "Internal",
        _ => string.Empty,
    };

    private sealed class MonitorBuilder
    {
        public MonitorBuilder(DisplayConfigNative.Luid adapterId, uint targetId)
        {
            AdapterId = adapterId;
            TargetId = targetId;
        }

        public DisplayConfigNative.Luid AdapterId { get; }
        public uint TargetId { get; }
        public bool IsActive { get; set; }
        public DisplayConfigNative.Luid? SourceAdapter { get; set; }
        public uint SourceId { get; set; }
        public string? GdiName { get; set; }
        public uint CurrentWidth { get; set; }
        public uint CurrentHeight { get; set; }
        public uint CurrentRefresh { get; set; }
    }
}
