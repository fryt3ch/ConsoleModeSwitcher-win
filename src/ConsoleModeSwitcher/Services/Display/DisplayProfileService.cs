namespace ConsoleModeSwitcher.Services;

public static class DisplayProfileService
{
    public static bool TryCapture(out DisplayProfileFile? profile, out string? error)
    {
        profile = null;
        error = null;

        try
        {
            if (!DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcOnlyActivePaths,
                    out var rawPaths,
                    out var rawModes,
                    out var queryError))
            {
                error = $"QueryDisplayConfig failed ({queryError}).";
                AppLogger.Warn($"Display capture failed: {error}");
                return false;
            }

            var (paths, modes) = Compact(rawPaths, rawModes);
            if (paths.Length == 0 || modes.Length == 0)
            {
                error = "No active display paths were found.";
                AppLogger.Warn($"Display capture failed: {error}");
                return false;
            }

            var file = new DisplayProfileFile
            {
                CreatedUtc = DateTime.UtcNow,
            };

            foreach (var mode in modes)
            {
                var model = new DisplayModeModel
                {
                    InfoType = mode.InfoType,
                    Id = mode.Id,
                    AdapterLow = mode.AdapterId.LowPart,
                    AdapterHigh = mode.AdapterId.HighPart,
                };

                if (mode.InfoType == DisplayConfigNative.ModeInfoTypeTarget)
                {
                    model.Target = new DisplayTargetModeModel
                    {
                        PixelRate = mode.TargetMode.TargetVideoSignalInfo.PixelRate,
                        HSyncNumerator = mode.TargetMode.TargetVideoSignalInfo.HSyncFreq.Numerator,
                        HSyncDenominator = mode.TargetMode.TargetVideoSignalInfo.HSyncFreq.Denominator,
                        VSyncNumerator = mode.TargetMode.TargetVideoSignalInfo.VSyncFreq.Numerator,
                        VSyncDenominator = mode.TargetMode.TargetVideoSignalInfo.VSyncFreq.Denominator,
                        ActiveWidth = mode.TargetMode.TargetVideoSignalInfo.ActiveSize.Cx,
                        ActiveHeight = mode.TargetMode.TargetVideoSignalInfo.ActiveSize.Cy,
                        TotalWidth = mode.TargetMode.TargetVideoSignalInfo.TotalSize.Cx,
                        TotalHeight = mode.TargetMode.TargetVideoSignalInfo.TotalSize.Cy,
                        VideoStandard = mode.TargetMode.TargetVideoSignalInfo.VideoStandard,
                        ScanLineOrdering = mode.TargetMode.TargetVideoSignalInfo.ScanLineOrdering,
                    };

                    var targetName = DisplayConfigNative.TryGetTargetName(mode.AdapterId, mode.Id);
                    if (targetName is not null)
                    {
                        model.Monitor = new DisplayMonitorModel
                        {
                            EdidManufactureId = targetName.Value.EdidManufactureId,
                            EdidProductCodeId = targetName.Value.EdidProductCodeId,
                            DevicePath = targetName.Value.MonitorDevicePath ?? string.Empty,
                            FriendlyName = targetName.Value.MonitorFriendlyDeviceName ?? string.Empty,
                            OutputTechnology = targetName.Value.OutputTechnology,
                        };

                        var hdr = DisplayConfigNative.TryGetHdrState(mode.AdapterId, mode.Id);
                        if (hdr is not null)
                        {
                            model.Monitor.HdrSupported = hdr.Value.Supported;
                            model.Monitor.HdrEnabled = hdr.Value.Enabled;
                            model.Monitor.HdrActive = hdr.Value.Active;
                            model.Monitor.HdrLegacy = hdr.Value.Legacy;
                        }
                    }
                }
                else if (mode.InfoType == DisplayConfigNative.ModeInfoTypeSource)
                {
                    model.Source = new DisplaySourceModeModel
                    {
                        Width = mode.SourceMode.Width,
                        Height = mode.SourceMode.Height,
                        PixelFormat = mode.SourceMode.PixelFormat,
                        PositionX = mode.SourceMode.Position.X,
                        PositionY = mode.SourceMode.Position.Y,
                    };
                }
                else
                {
                    continue;
                }

                file.Modes.Add(model);
            }

            foreach (var path in paths)
            {
                file.Paths.Add(new DisplayPathModel
                {
                    SourceAdapterLow = path.SourceInfo.AdapterId.LowPart,
                    SourceAdapterHigh = path.SourceInfo.AdapterId.HighPart,
                    SourceId = path.SourceInfo.Id,
                    SourceModeIndex = path.SourceInfo.ModeInfoIdx,
                    SourceStatusFlags = path.SourceInfo.StatusFlags,
                    TargetAdapterLow = path.TargetInfo.AdapterId.LowPart,
                    TargetAdapterHigh = path.TargetInfo.AdapterId.HighPart,
                    TargetId = path.TargetInfo.Id,
                    TargetModeIndex = path.TargetInfo.ModeInfoIdx,
                    OutputTechnology = path.TargetInfo.OutputTechnology,
                    Rotation = path.TargetInfo.Rotation,
                    Scaling = path.TargetInfo.Scaling,
                    RefreshNumerator = path.TargetInfo.RefreshRate.Numerator,
                    RefreshDenominator = path.TargetInfo.RefreshRate.Denominator,
                    ScanLineOrdering = path.TargetInfo.ScanLineOrdering,
                    TargetAvailable = path.TargetInfo.TargetAvailable,
                    TargetStatusFlags = path.TargetInfo.StatusFlags,
                    Flags = path.Flags,
                });
            }

            profile = file;
            AppLogger.Info($"Captured display profile: {file.Paths.Count} path(s), {file.Modes.Count} mode(s).");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLogger.Error("Failed to capture display profile", ex);
            return false;
        }
    }

    public static bool TryApply(DisplayProfileFile profile, out string? error)
    {
        error = null;

        try
        {
            if (!TryToNative(profile, out var paths, out var modes, out var conversionError))
            {
                error = conversionError;
                AppLogger.Warn($"Display profile is invalid: {conversionError}");
                return false;
            }

            var hasCurrent = DisplayConfigNative.TryQuery(
                DisplayConfigNative.QdcAllPaths,
                out var currentPaths,
                out var currentModes,
                out var queryError);

            if (hasCurrent)
            {
                var currentTargets = BuildTargets(currentModes);

                MatchAdapterIds(paths, modes, currentPaths);
                if (DisplayConfigNative.TrySet(paths, modes, out var setError))
                {
                    AppLogger.Info("Applied display profile using adapter-id matching.");
                    ApplyHdrStates(profile);
                    return true;
                }

                if (!TryToNative(profile, out paths, out modes, out _))
                {
                    error = conversionError;
                    return false;
                }

                MatchMonitors(profile, paths, modes, currentPaths, currentTargets);
                if (DisplayConfigNative.TrySet(paths, modes, out setError))
                {
                    AppLogger.Info("Applied display profile using monitor matching.");
                    ApplyHdrStates(profile);
                    return true;
                }

                if (!TryToNative(profile, out paths, out modes, out _))
                {
                    error = conversionError;
                    return false;
                }

                MatchAdapterIdsRadical(paths, modes, currentPaths);
                if (DisplayConfigNative.TrySet(paths, modes, out setError))
                {
                    AppLogger.Info("Applied display profile using adapter-id replacement.");
                    ApplyHdrStates(profile);
                    return true;
                }

                error = $"SetDisplayConfig failed ({setError}). QueryDisplayConfig error: {queryError}.";
            }
            else
            {
                if (DisplayConfigNative.TrySet(paths, modes, out var setError))
                {
                    AppLogger.Info("Applied display profile without adapter matching.");
                    ApplyHdrStates(profile);
                    return true;
                }

                error = $"SetDisplayConfig failed ({setError}). QueryDisplayConfig error: {queryError}.";
            }

            AppLogger.Warn($"Failed to apply display profile: {error}");
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLogger.Error("Failed to apply display profile", ex);
            return false;
        }
    }

    private static (DisplayConfigNative.PathInfo[] Paths, DisplayConfigNative.ModeInfo[] Modes) Compact(
        DisplayConfigNative.PathInfo[] rawPaths,
        DisplayConfigNative.ModeInfo[] rawModes)
    {
        var modeMap = new int[rawModes.Length];
        var modes = new List<DisplayConfigNative.ModeInfo>();

        for (var i = 0; i < rawModes.Length; i++)
        {
            var mode = rawModes[i];
            if (mode.InfoType != DisplayConfigNative.ModeInfoTypeSource &&
                mode.InfoType != DisplayConfigNative.ModeInfoTypeTarget)
            {
                modeMap[i] = -1;
                continue;
            }

            modeMap[i] = modes.Count;
            modes.Add(mode);
        }

        var paths = new List<DisplayConfigNative.PathInfo>();
        foreach (var path in rawPaths)
        {
            if (!path.TargetInfo.TargetAvailable)
            {
                continue;
            }

            var copy = path;
            copy.SourceInfo.ModeInfoIdx = Remap(copy.SourceInfo.ModeInfoIdx, modeMap);
            copy.TargetInfo.ModeInfoIdx = Remap(copy.TargetInfo.ModeInfoIdx, modeMap);

            if (copy.SourceInfo.ModeInfoIdx == DisplayConfigNative.ModeIdxInvalid ||
                copy.TargetInfo.ModeInfoIdx == DisplayConfigNative.ModeIdxInvalid)
            {
                continue;
            }

            paths.Add(copy);
        }

        return (paths.ToArray(), modes.ToArray());
    }

    private static uint Remap(uint index, int[] map)
    {
        if (index == DisplayConfigNative.ModeIdxInvalid || index >= (uint)map.Length)
        {
            return DisplayConfigNative.ModeIdxInvalid;
        }

        var mapped = map[index];
        return mapped < 0 ? DisplayConfigNative.ModeIdxInvalid : (uint)mapped;
    }

    private static bool TryToNative(
        DisplayProfileFile profile,
        out DisplayConfigNative.PathInfo[] paths,
        out DisplayConfigNative.ModeInfo[] modes,
        out string? error)
    {
        paths = Array.Empty<DisplayConfigNative.PathInfo>();
        modes = Array.Empty<DisplayConfigNative.ModeInfo>();
        error = null;

        if (profile.Paths.Count == 0 || profile.Modes.Count == 0)
        {
            error = "Profile has no display paths or modes.";
            return false;
        }

        var modeArray = new DisplayConfigNative.ModeInfo[profile.Modes.Count];
        for (var i = 0; i < profile.Modes.Count; i++)
        {
            var model = profile.Modes[i];
            var mode = new DisplayConfigNative.ModeInfo
            {
                InfoType = model.InfoType,
                Id = model.Id,
                AdapterId = new DisplayConfigNative.Luid
                {
                    LowPart = model.AdapterLow,
                    HighPart = model.AdapterHigh,
                },
            };

            if (model.InfoType == DisplayConfigNative.ModeInfoTypeTarget && model.Target is not null)
            {
                mode.TargetMode = new DisplayConfigNative.TargetMode
                {
                    TargetVideoSignalInfo = new DisplayConfigNative.VideoSignalInfo
                    {
                        PixelRate = model.Target.PixelRate,
                        HSyncFreq = new DisplayConfigNative.Rational
                        {
                            Numerator = model.Target.HSyncNumerator,
                            Denominator = model.Target.HSyncDenominator,
                        },
                        VSyncFreq = new DisplayConfigNative.Rational
                        {
                            Numerator = model.Target.VSyncNumerator,
                            Denominator = model.Target.VSyncDenominator,
                        },
                        ActiveSize = new DisplayConfigNative.Region2D
                        {
                            Cx = model.Target.ActiveWidth,
                            Cy = model.Target.ActiveHeight,
                        },
                        TotalSize = new DisplayConfigNative.Region2D
                        {
                            Cx = model.Target.TotalWidth,
                            Cy = model.Target.TotalHeight,
                        },
                        VideoStandard = model.Target.VideoStandard,
                        ScanLineOrdering = model.Target.ScanLineOrdering,
                    },
                };
            }
            else if (model.InfoType == DisplayConfigNative.ModeInfoTypeSource && model.Source is not null)
            {
                mode.SourceMode = new DisplayConfigNative.SourceMode
                {
                    Width = model.Source.Width,
                    Height = model.Source.Height,
                    PixelFormat = model.Source.PixelFormat,
                    Position = new DisplayConfigNative.PointL
                    {
                        X = model.Source.PositionX,
                        Y = model.Source.PositionY,
                    },
                };
            }

            modeArray[i] = mode;
        }

        var pathArray = new DisplayConfigNative.PathInfo[profile.Paths.Count];
        for (var i = 0; i < profile.Paths.Count; i++)
        {
            var model = profile.Paths[i];
            if (model.SourceModeIndex >= modeArray.Length || model.TargetModeIndex >= modeArray.Length)
            {
                error = "Profile contains invalid mode indices.";
                return false;
            }

            pathArray[i] = new DisplayConfigNative.PathInfo
            {
                SourceInfo = new DisplayConfigNative.PathSourceInfo
                {
                    AdapterId = new DisplayConfigNative.Luid
                    {
                        LowPart = model.SourceAdapterLow,
                        HighPart = model.SourceAdapterHigh,
                    },
                    Id = model.SourceId,
                    ModeInfoIdx = model.SourceModeIndex,
                    StatusFlags = model.SourceStatusFlags,
                },
                TargetInfo = new DisplayConfigNative.PathTargetInfo
                {
                    AdapterId = new DisplayConfigNative.Luid
                    {
                        LowPart = model.TargetAdapterLow,
                        HighPart = model.TargetAdapterHigh,
                    },
                    Id = model.TargetId,
                    ModeInfoIdx = model.TargetModeIndex,
                    OutputTechnology = model.OutputTechnology,
                    Rotation = model.Rotation,
                    Scaling = model.Scaling,
                    RefreshRate = new DisplayConfigNative.Rational
                    {
                        Numerator = model.RefreshNumerator,
                        Denominator = model.RefreshDenominator,
                    },
                    ScanLineOrdering = model.ScanLineOrdering,
                    TargetAvailable = model.TargetAvailable,
                    StatusFlags = model.TargetStatusFlags,
                },
                Flags = model.Flags,
            };
        }

        paths = pathArray;
        modes = modeArray;
        return true;
    }

    private static void MatchAdapterIds(
        DisplayConfigNative.PathInfo[] paths,
        DisplayConfigNative.ModeInfo[] modes,
        DisplayConfigNative.PathInfo[] currentPaths)
    {
        for (var i = 0; i < paths.Length; i++)
        {
            for (var j = 0; j < currentPaths.Length; j++)
            {
                var path = paths[i];
                var current = currentPaths[j];

                if (path.SourceInfo.Id != current.SourceInfo.Id ||
                    path.TargetInfo.Id != current.TargetInfo.Id)
                {
                    continue;
                }

                path.SourceInfo.AdapterId = current.SourceInfo.AdapterId;
                path.TargetInfo.AdapterId = current.TargetInfo.AdapterId;
                paths[i] = path;
                break;
            }
        }

        SyncModeAdapters(paths, modes);
    }

    private static void MatchMonitors(
        DisplayProfileFile profile,
        DisplayConfigNative.PathInfo[] paths,
        DisplayConfigNative.ModeInfo[] modes,
        DisplayConfigNative.PathInfo[] currentPaths,
        List<CurrentTarget> currentTargets)
    {
        for (var i = 0; i < profile.Modes.Count && i < modes.Length; i++)
        {
            var savedMode = profile.Modes[i];
            if (savedMode.InfoType != DisplayConfigNative.ModeInfoTypeTarget ||
                savedMode.Monitor is null)
            {
                continue;
            }

            var oldAdapter = modes[i].AdapterId;
            var oldTargetId = modes[i].Id;
            var match = currentTargets.FirstOrDefault(target => IsSameMonitor(savedMode.Monitor, target));
            if (match is null)
            {
                continue;
            }

            for (var p = 0; p < paths.Length; p++)
            {
                var path = paths[p];

                if (path.TargetInfo.AdapterId.LowPart != oldAdapter.LowPart ||
                    path.TargetInfo.AdapterId.HighPart != oldAdapter.HighPart ||
                    path.TargetInfo.Id != oldTargetId)
                {
                    continue;
                }

                path.TargetInfo.AdapterId = match.AdapterId;
                path.TargetInfo.Id = match.TargetId;

                var foundCurrentPath = false;
                var currentPath = default(DisplayConfigNative.PathInfo);

                for (var c = 0; c < currentPaths.Length; c++)
                {
                    var candidate = currentPaths[c];
                    if (candidate.TargetInfo.AdapterId.LowPart != match.AdapterId.LowPart ||
                        candidate.TargetInfo.AdapterId.HighPart != match.AdapterId.HighPart ||
                        candidate.TargetInfo.Id != match.TargetId)
                    {
                        continue;
                    }

                    currentPath = candidate;
                    foundCurrentPath = true;
                    break;
                }

                path.SourceInfo.AdapterId = foundCurrentPath
                    ? currentPath.SourceInfo.AdapterId
                    : match.AdapterId;

                paths[p] = path;
            }
        }

        SyncModeAdapters(paths, modes);
    }

    private static void MatchAdapterIdsRadical(
        DisplayConfigNative.PathInfo[] paths,
        DisplayConfigNative.ModeInfo[] modes,
        DisplayConfigNative.PathInfo[] currentPaths)
    {
        for (var i = 0; i < paths.Length; i++)
        {
            for (var j = 0; j < currentPaths.Length; j++)
            {
                var path = paths[i];
                var current = currentPaths[j];

                if (path.SourceInfo.Id != current.SourceInfo.Id ||
                    path.TargetInfo.Id != current.TargetInfo.Id)
                {
                    continue;
                }

                var oldLow = path.SourceInfo.AdapterId.LowPart;
                var newLow = current.SourceInfo.AdapterId.LowPart;
                var newHigh = current.SourceInfo.AdapterId.HighPart;

                for (var k = 0; k < paths.Length; k++)
                {
                    var candidate = paths[k];

                    if (candidate.SourceInfo.AdapterId.LowPart == oldLow)
                    {
                        candidate.SourceInfo.AdapterId = new DisplayConfigNative.Luid
                        {
                            LowPart = newLow,
                            HighPart = newHigh,
                        };
                    }

                    if (candidate.TargetInfo.AdapterId.LowPart == oldLow)
                    {
                        candidate.TargetInfo.AdapterId = new DisplayConfigNative.Luid
                        {
                            LowPart = newLow,
                            HighPart = newHigh,
                        };
                    }

                    paths[k] = candidate;
                }

                for (var k = 0; k < modes.Length; k++)
                {
                    var mode = modes[k];
                    if (mode.AdapterId.LowPart == oldLow)
                    {
                        mode.AdapterId = new DisplayConfigNative.Luid
                        {
                            LowPart = newLow,
                            HighPart = newHigh,
                        };
                        modes[k] = mode;
                    }
                }

                break;
            }
        }
    }

    private static void SyncModeAdapters(
        DisplayConfigNative.PathInfo[] paths,
        DisplayConfigNative.ModeInfo[] modes)
    {
        for (var i = 0; i < modes.Length; i++)
        {
            var mode = modes[i];

            if (mode.InfoType == DisplayConfigNative.ModeInfoTypeTarget)
            {
                foreach (var path in paths)
                {
                    if (path.TargetInfo.ModeInfoIdx != i && path.TargetInfo.Id != mode.Id)
                    {
                        continue;
                    }

                    mode.AdapterId = path.TargetInfo.AdapterId;
                    mode.Id = path.TargetInfo.Id;
                    modes[i] = mode;
                    break;
                }
            }
            else if (mode.InfoType == DisplayConfigNative.ModeInfoTypeSource)
            {
                foreach (var path in paths)
                {
                    if (path.SourceInfo.ModeInfoIdx != i && path.SourceInfo.Id != mode.Id)
                    {
                        continue;
                    }

                    mode.AdapterId = path.SourceInfo.AdapterId;
                    mode.Id = path.SourceInfo.Id;
                    modes[i] = mode;
                    break;
                }
            }
        }
    }

    private static void ApplyHdrStates(DisplayProfileFile profile)
    {
        var hasHdr = profile.Modes.Any(mode =>
            mode.InfoType == DisplayConfigNative.ModeInfoTypeTarget &&
            mode.Monitor is { HdrSupported: true, HdrEnabled: not null });

        if (!hasHdr)
        {
            return;
        }

        try
        {
            Thread.Sleep(250);

            if (!DisplayConfigNative.TryQuery(
                    DisplayConfigNative.QdcOnlyActivePaths,
                    out _,
                    out var modes,
                    out var queryError))
            {
                AppLogger.Warn($"HDR apply skipped: QueryDisplayConfig failed ({queryError}).");
                return;
            }

            var targets = BuildTargets(modes);

            foreach (var mode in profile.Modes)
            {
                if (mode.InfoType != DisplayConfigNative.ModeInfoTypeTarget ||
                    mode.Monitor is not { HdrSupported: true, HdrEnabled: not null })
                {
                    continue;
                }

                var monitorName = MonitorDisplayName(mode.Monitor);
                var match = targets.FirstOrDefault(target => IsSameMonitor(mode.Monitor, target));
                if (match is null)
                {
                    AppLogger.Warn($"HDR: monitor '{monitorName}' not found.");
                    continue;
                }

                var current = DisplayConfigNative.TryGetHdrState(match.AdapterId, match.TargetId);
                if (current is null)
                {
                    AppLogger.Warn($"HDR: state is unavailable for '{monitorName}'.");
                    continue;
                }

                if (!current.Value.Supported)
                {
                    AppLogger.Info($"HDR: not supported on '{monitorName}'.");
                    continue;
                }

                var desired = mode.Monitor.HdrEnabled.Value;
                if (current.Value.Enabled == desired)
                {
                    continue;
                }

                if (DisplayConfigNative.TrySetHdrState(match.AdapterId, match.TargetId, desired, out var setError))
                {
                    AppLogger.Info($"HDR {(desired ? "enabled" : "disabled")} on '{monitorName}'.");
                }
                else
                {
                    AppLogger.Warn($"Failed to set HDR on '{monitorName}' ({setError}).");
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to apply HDR states", ex);
        }
    }

    private static string MonitorDisplayName(DisplayMonitorModel monitor)
    {
        if (!string.IsNullOrWhiteSpace(monitor.FriendlyName))
        {
            return monitor.FriendlyName;
        }

        return !string.IsNullOrWhiteSpace(monitor.DevicePath)
            ? monitor.DevicePath
            : "display";
    }

    private static List<CurrentTarget> BuildTargets(DisplayConfigNative.ModeInfo[] modes)
    {
        var result = new List<CurrentTarget>();

        foreach (var mode in modes)
        {
            if (mode.InfoType != DisplayConfigNative.ModeInfoTypeTarget)
            {
                continue;
            }

            var name = DisplayConfigNative.TryGetTargetName(mode.AdapterId, mode.Id);
            result.Add(new CurrentTarget(
                mode.AdapterId,
                mode.Id,
                name?.MonitorDevicePath ?? string.Empty,
                name?.MonitorFriendlyDeviceName ?? string.Empty,
                name?.EdidManufactureId ?? 0,
                name?.EdidProductCodeId ?? 0));
        }

        return result;
    }

    private static bool IsSameMonitor(DisplayMonitorModel saved, CurrentTarget current)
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

    private sealed record CurrentTarget(
        DisplayConfigNative.Luid AdapterId,
        uint TargetId,
        string DevicePath,
        string FriendlyName,
        ushort EdidManufactureId,
        ushort EdidProductCodeId);
}
