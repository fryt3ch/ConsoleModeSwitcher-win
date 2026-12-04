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

            var identity = CreateIdentity(builder.AdapterId, builder.TargetId, targetName, hdr);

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

            if (modeSet.Count == 0 &&
                DisplayConfigNative.TryGetTargetPreferredMode(builder.AdapterId, builder.TargetId) is { } preferred)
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
                CurrentWidth = builder.CurrentWidth,
                CurrentHeight = builder.CurrentHeight,
                CurrentRefreshHz = builder.CurrentRefresh,
                Modes = modeOptions,
            });
        }

        return monitors
            .OrderByDescending(monitor => monitor.IsActive)
            .ThenBy(monitor => monitor.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool TryCaptureCurrent(out MonitorProfileFile? draft)
    {
        draft = null;

        try
        {
            if (!DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcOnlyActivePaths,
                    out var paths,
                    out var modes,
                    out var error))
            {
                AppLogger.Warn($"Failed to capture the current display layout ({error}).");
                return false;
            }

            var configs = new List<MonitorConfigFile>();

            foreach (var path in paths)
            {
                if ((path.Flags & DisplayConfigNative.PathActive) == 0)
                {
                    continue;
                }

                var targetMode = FindMode(path.TargetInfo.ModeInfoIdx, modes, DisplayConfigNative.ModeInfoTypeTarget);
                var sourceMode = FindMode(path.SourceInfo.ModeInfoIdx, modes, DisplayConfigNative.ModeInfoTypeSource);

                if (targetMode is null || sourceMode is null)
                {
                    continue;
                }

                var targetName = DisplayConfigNative.TryGetTargetName(
                    path.TargetInfo.AdapterId,
                    path.TargetInfo.Id);
                var hdr = DisplayConfigNative.TryGetHdrState(
                    path.TargetInfo.AdapterId,
                    path.TargetInfo.Id);
                var identity = CreateIdentity(path.TargetInfo.AdapterId, path.TargetInfo.Id, targetName, hdr);

                var signal = targetMode.Value.TargetMode.TargetVideoSignalInfo;
                var width = sourceMode.Value.SourceMode.Width;
                var height = sourceMode.Value.SourceMode.Height;
                var refresh = signal.VSyncFreq.Denominator != 0
                    ? (uint)Math.Round((double)signal.VSyncFreq.Numerator / signal.VSyncFreq.Denominator)
                    : (uint)Math.Round(
                        (double)path.TargetInfo.RefreshRate.Numerator /
                        Math.Max(1u, path.TargetInfo.RefreshRate.Denominator));

                if (width < 640 || height < 480)
                {
                    width = signal.ActiveSize.Cx;
                    height = signal.ActiveSize.Cy;
                }

                configs.Add(new MonitorConfigFile
                {
                    Monitor = identity,
                    Width = width,
                    Height = height,
                    RefreshHz = refresh == 0 ? 60 : refresh,
                    X = sourceMode.Value.SourceMode.Position.X,
                    Y = sourceMode.Value.SourceMode.Position.Y,
                    Primary = sourceMode.Value.SourceMode.Position.X == 0 &&
                              sourceMode.Value.SourceMode.Position.Y == 0,
                    Enabled = true,
                    HdrEnabled = identity.HdrSupported == true ? identity.HdrEnabled : null,
                });
            }

            if (configs.Count == 0)
            {
                return false;
            }

            var primary = configs.FirstOrDefault(config => config.Primary) ?? configs[0];
            foreach (var config in configs)
            {
                config.X -= primary.X;
                config.Y -= primary.Y;
                config.Primary = ReferenceEquals(config, primary);
            }

            draft = new MonitorProfileFile
            {
                Version = 3,
                Monitors = configs,
                CreatedUtc = DateTime.UtcNow,
            };

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to capture the current display layout", ex);
            return false;
        }
    }

    public static bool TryApply(MonitorProfileFile profile, out string? error)
    {
        error = null;

        try
        {
            var enabled = (profile.Monitors ?? new List<MonitorConfigFile>())
                .Where(config => config.Enabled)
                .ToList();

            if (enabled.Count == 0)
            {
                error = "NoEnabledDisplays";
                return false;
            }

            foreach (var config in enabled)
            {
                if (config.Width < 640 || config.Height < 480 || config.RefreshHz == 0)
                {
                    error = "DisplayModeUnsupported";
                    return false;
                }
            }

            var primaryConfig = enabled.FirstOrDefault(config => config.Primary) ?? enabled[0];
            if (enabled.Count(config => config.Primary) > 1)
            {
                error = "PrimaryRequired";
                return false;
            }

            var monitors = GetMonitors();
            if (monitors.Count == 0)
            {
                error = "MonitorNotConnected";
                return false;
            }

            var plans = new List<TargetPlan>();

            foreach (var config in enabled)
            {
                var match = monitors.FirstOrDefault(monitor =>
                    IsSameMonitor(config.Monitor, monitor.Identity));

                if (match is null)
                {
                    if (ReferenceEquals(config, primaryConfig))
                    {
                        error = "MonitorNotConnected";
                        AppLogger.Warn(
                            $"Primary display is not connected: {MonitorDisplayName(config.Monitor)}.");
                        return false;
                    }

                    AppLogger.Warn(
                        $"Display is not connected, skipping: {MonitorDisplayName(config.Monitor)}.");
                    continue;
                }

                plans.Add(new TargetPlan(
                    config,
                    match,
                    config.X - primaryConfig.X,
                    config.Y - primaryConfig.Y,
                    ReferenceEquals(config, primaryConfig)));
            }

            if (plans.Count == 0)
            {
                error = "MonitorNotConnected";
                return false;
            }

            if (!plans.Any(plan => plan.IsPrimary))
            {
                plans[0].IsPrimary = true;
                plans[0].X = 0;
                plans[0].Y = 0;
            }

            if (HasOverlap(plans))
            {
                error = "LayoutOverlap";
                AppLogger.Warn("Display profile layout contains overlapping monitors.");
                return false;
            }

            if (!DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcAllPaths,
                    out var allPaths,
                    out var allModes,
                    out var queryError))
            {
                error = "ProfileApplyFailed";
                AppLogger.Warn($"Failed to query display paths ({queryError}).");
                return false;
            }

            if (!TryBuildProvisionalConfig(allPaths, allModes, plans, out var provisionPaths, out var provisionModes))
            {
                error = "ProfileApplyFailed";
                return false;
            }

            if (!DisplayConfigNative.TrySet(provisionPaths, provisionModes, out var activateError))
            {
                AppLogger.Warn(
                    $"Failed to activate the profile displays ({activateError}); retrying with the extended topology.");

                if (!DisplayConfigNative.TrySetTopologyExtend(out _) ||
                    !DisplayConfigNative.TryQuery(
                        DisplayConfigNative.QdcAllPaths,
                        out allPaths,
                        out allModes,
                        out _) ||
                    !TryBuildProvisionalConfig(
                        allPaths,
                        allModes,
                        plans,
                        out provisionPaths,
                        out provisionModes) ||
                    !DisplayConfigNative.TrySet(provisionPaths, provisionModes, out activateError))
                {
                    error = "ProfileApplyFailed";
                    AppLogger.Warn($"Failed to activate the profile displays ({activateError}).");
                    return false;
                }
            }

            Thread.Sleep(300);

            var applied = new List<TargetPlan>();

            if (DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcOnlyActivePaths,
                    out var activePaths,
                    out _,
                    out _))
            {
                foreach (var plan in plans)
                {
                    if (!TryFindTargetPath(
                            activePaths,
                            plan.Monitor.AdapterLow,
                            plan.Monitor.AdapterHigh,
                            plan.Monitor.TargetId,
                            out var activePath))
                    {
                        if (plan.IsPrimary)
                        {
                            error = "MonitorNotConnected";
                            AppLogger.Warn($"Primary display did not become active: {plan.Monitor.DisplayName}.");
                            return false;
                        }

                        continue;
                    }

                    var gdiName = DisplayConfigNative.TryGetSourceName(
                                      activePath.SourceInfo.AdapterId,
                                      activePath.SourceInfo.Id)
                                  ?? DisplayConfigNative.TryFindGdiDeviceForMonitorPath(plan.Config.Monitor.DevicePath);

                    if (string.IsNullOrWhiteSpace(gdiName))
                    {
                        AppLogger.Warn($"Failed to resolve the display device for '{plan.Monitor.DisplayName}'.");
                        if (plan.IsPrimary)
                        {
                            error = "MonitorNotConnected";
                            return false;
                        }

                        continue;
                    }

                    if (!DisplayConfigNative.TryChangeDisplayMode(
                            gdiName,
                            plan.Config.Width,
                            plan.Config.Height,
                            plan.Config.RefreshHz,
                            out var changeError))
                    {
                        AppLogger.Warn(
                            $"Failed to set {plan.Config.Width}x{plan.Config.Height}@{plan.Config.RefreshHz} on '{plan.Monitor.DisplayName}' ({changeError}).");

                        if (plan.IsPrimary)
                        {
                            error = "DisplayModeUnsupported";
                            return false;
                        }
                    }

                    applied.Add(plan);
                }
            }
            else
            {
                error = "ProfileApplyFailed";
                return false;
            }

            Thread.Sleep(200);

            if (!DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcOnlyActivePaths,
                    out var finalPaths,
                    out var finalModes,
                    out var finalQueryError) ||
                !TryBuildFinalConfig(finalPaths, finalModes, applied, out var finalPathArray, out var finalModeArray))
            {
                error = "ProfileApplyFailed";
                AppLogger.Warn($"Failed to build the final display configuration ({finalQueryError}).");
                return false;
            }

            if (!DisplayConfigNative.TrySet(finalPathArray, finalModeArray, out var finalError))
            {
                error = "ProfileApplyFailed";
                AppLogger.Warn($"Failed to apply the final display configuration ({finalError}).");
                return false;
            }

            foreach (var plan in applied)
            {
                if (plan.Config.HdrEnabled.HasValue)
                {
                    ApplyHdr(plan.Monitor, plan.Config.HdrEnabled.Value);
                }
            }

            var summary = string.Join(
                ", ",
                applied.Select(plan =>
                    $"{plan.Monitor.DisplayName} {plan.Config.Width}x{plan.Config.Height}@{plan.Config.RefreshHz}{(plan.IsPrimary ? " (primary)" : string.Empty)}"));
            AppLogger.Info($"Applied display profile '{profile.Name}': {summary}.");
            return true;
        }
        catch (Exception ex)
        {
            error = "ProfileApplyFailed";
            AppLogger.Error("Failed to apply monitor profile", ex);
            return false;
        }
    }

    private static bool TryBuildProvisionalConfig(
        DisplayConfigNative.PathInfo[] paths,
        DisplayConfigNative.ModeInfo[] modes,
        List<TargetPlan> plans,
        out DisplayConfigNative.PathInfo[] pathArray,
        out DisplayConfigNative.ModeInfo[] modeArray)
    {
        var builtPaths = new List<DisplayConfigNative.PathInfo>();
        var builtModes = new List<DisplayConfigNative.ModeInfo>();
        var cursor = 0;

        foreach (var plan in plans)
        {
            if (!TryFindTargetPath(
                    paths,
                    plan.Monitor.AdapterLow,
                    plan.Monitor.AdapterHigh,
                    plan.Monitor.TargetId,
                    out var path))
            {
                continue;
            }

            if (!TryBuildTargetMode(path, modes, cursor, out var sourceMode, out var targetMode, out var modeError))
            {
                AppLogger.Warn(
                    $"Failed to build a mode for '{plan.Monitor.DisplayName}' ({modeError}).");

                if (plan.IsPrimary)
                {
                    pathArray = Array.Empty<DisplayConfigNative.PathInfo>();
                    modeArray = Array.Empty<DisplayConfigNative.ModeInfo>();
                    return false;
                }

                continue;
            }

            path.Flags = DisplayConfigNative.PathActive;
            path.SourceInfo.StatusFlags = DisplayConfigNative.PathActive;
            path.TargetInfo.StatusFlags = DisplayConfigNative.PathActive;
            path.SourceInfo.ModeInfoIdx = (uint)builtModes.Count;
            builtModes.Add(sourceMode);
            path.TargetInfo.ModeInfoIdx = (uint)builtModes.Count;
            builtModes.Add(targetMode);
            builtPaths.Add(path);

            cursor += (int)sourceMode.SourceMode.Width;
        }

        pathArray = builtPaths.ToArray();
        modeArray = builtModes.ToArray();
        return pathArray.Length > 0;
    }

    private static bool TryBuildFinalConfig(
        DisplayConfigNative.PathInfo[] paths,
        DisplayConfigNative.ModeInfo[] modes,
        List<TargetPlan> plans,
        out DisplayConfigNative.PathInfo[] pathArray,
        out DisplayConfigNative.ModeInfo[] modeArray)
    {
        var builtPaths = new List<DisplayConfigNative.PathInfo>();
        var builtModes = new List<DisplayConfigNative.ModeInfo>();

        foreach (var plan in plans)
        {
            if (!TryFindTargetPath(
                    paths,
                    plan.Monitor.AdapterLow,
                    plan.Monitor.AdapterHigh,
                    plan.Monitor.TargetId,
                    out var path) ||
                path.SourceInfo.ModeInfoIdx == DisplayConfigNative.ModeIdxInvalid ||
                path.TargetInfo.ModeInfoIdx == DisplayConfigNative.ModeIdxInvalid ||
                path.SourceInfo.ModeInfoIdx >= modes.Length ||
                path.TargetInfo.ModeInfoIdx >= modes.Length)
            {
                if (plan.IsPrimary)
                {
                    pathArray = Array.Empty<DisplayConfigNative.PathInfo>();
                    modeArray = Array.Empty<DisplayConfigNative.ModeInfo>();
                    return false;
                }

                continue;
            }

            var sourceMode = modes[(int)path.SourceInfo.ModeInfoIdx];
            var targetMode = modes[(int)path.TargetInfo.ModeInfoIdx];
            sourceMode.SourceMode.Position = new DisplayConfigNative.PointL
            {
                X = plan.IsPrimary ? 0 : plan.X,
                Y = plan.IsPrimary ? 0 : plan.Y,
            };

            path.Flags = DisplayConfigNative.PathActive;
            path.SourceInfo.StatusFlags = DisplayConfigNative.PathActive;
            path.TargetInfo.StatusFlags = DisplayConfigNative.PathActive;
            path.SourceInfo.ModeInfoIdx = (uint)builtModes.Count;
            builtModes.Add(sourceMode);
            path.TargetInfo.ModeInfoIdx = (uint)builtModes.Count;
            builtModes.Add(targetMode);
            builtPaths.Add(path);
        }

        pathArray = builtPaths.ToArray();
        modeArray = builtModes.ToArray();
        return pathArray.Length > 0;
    }

    private static bool TryBuildTargetMode(
        DisplayConfigNative.PathInfo path,
        DisplayConfigNative.ModeInfo[] modes,
        int x,
        out DisplayConfigNative.ModeInfo sourceMode,
        out DisplayConfigNative.ModeInfo targetMode,
        out string? error)
    {
        error = null;

        var hasSourceMode =
            path.SourceInfo.ModeInfoIdx != DisplayConfigNative.ModeIdxInvalid &&
            path.SourceInfo.ModeInfoIdx < modes.Length &&
            modes[(int)path.SourceInfo.ModeInfoIdx].InfoType == DisplayConfigNative.ModeInfoTypeSource;

        var hasTargetMode =
            path.TargetInfo.ModeInfoIdx != DisplayConfigNative.ModeIdxInvalid &&
            path.TargetInfo.ModeInfoIdx < modes.Length &&
            modes[(int)path.TargetInfo.ModeInfoIdx].InfoType == DisplayConfigNative.ModeInfoTypeTarget;

        if (hasSourceMode && hasTargetMode)
        {
            sourceMode = modes[(int)path.SourceInfo.ModeInfoIdx];
            targetMode = modes[(int)path.TargetInfo.ModeInfoIdx];
        }
        else
        {
            var preferred = DisplayConfigNative.TryGetTargetPreferredMode(
                path.TargetInfo.AdapterId,
                path.TargetInfo.Id);

            if (preferred is null)
            {
                sourceMode = default;
                targetMode = default;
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

        sourceMode.SourceMode.Position = new DisplayConfigNative.PointL { X = x, Y = 0 };
        return true;
    }

    private static bool HasOverlap(List<TargetPlan> plans)
    {
        for (var i = 0; i < plans.Count; i++)
        {
            for (var j = i + 1; j < plans.Count; j++)
            {
                if (RectanglesOverlap(plans[i], plans[j]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool RectanglesOverlap(TargetPlan left, TargetPlan right)
    {
        var leftRight = (long)left.X + left.Config.Width;
        var rightRight = (long)right.X + right.Config.Width;
        var leftBottom = (long)left.Y + left.Config.Height;
        var rightBottom = (long)right.Y + right.Config.Height;

        return left.X < rightRight &&
               right.X < leftRight &&
               left.Y < rightBottom &&
               right.Y < leftBottom;
    }

    private static DisplayConfigNative.ModeInfo? FindMode(
        uint index,
        DisplayConfigNative.ModeInfo[] modes,
        uint infoType)
    {
        if (index == DisplayConfigNative.ModeIdxInvalid || index >= modes.Length)
        {
            return null;
        }

        var mode = modes[(int)index];
        return mode.InfoType == infoType ? mode : null;
    }

    private static DisplayMonitorModel CreateIdentity(
        DisplayConfigNative.Luid adapterId,
        uint targetId,
        DisplayConfigNative.TargetDeviceName? targetName,
        DisplayConfigNative.HdrState? hdr)
    {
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

        return identity;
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

    private sealed class TargetPlan
    {
        public TargetPlan(MonitorConfigFile config, MonitorOption monitor, int x, int y, bool isPrimary)
        {
            Config = config;
            Monitor = monitor;
            X = x;
            Y = y;
            IsPrimary = isPrimary;
        }

        public MonitorConfigFile Config { get; }
        public MonitorOption Monitor { get; }
        public int X { get; set; }
        public int Y { get; set; }
        public bool IsPrimary { get; set; }
    }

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
