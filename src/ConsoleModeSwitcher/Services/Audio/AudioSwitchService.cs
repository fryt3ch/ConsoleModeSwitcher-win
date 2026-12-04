namespace ConsoleModeSwitcher.Services;

public static class AudioSwitchService
{
    private static readonly object Gate = new();

    private static AudioEndpointRef? _pendingTarget;
    private static HashSet<string>? _pendingBlacklist;
    private static bool _pendingLogged;
    private static AudioEndpointRef? _sessionSnapshot;
    private static bool _switchedThisSession;

    public static IReadOnlyList<AudioDeviceInfo> GetDevices() =>
        AudioDeviceNative.EnumerateRenderDevices();

    public static AudioEndpointRef? GetDefaultOutput() =>
        AudioDeviceNative.GetDefaultOutput();

    public static void BeginSession()
    {
        lock (Gate)
        {
            _sessionSnapshot = AudioDeviceNative.GetDefaultOutput();
            _switchedThisSession = false;
            ClearPendingLocked();
        }
    }

    public static void EndSession()
    {
        AudioEndpointRef? restore = null;

        lock (Gate)
        {
            if (_switchedThisSession && _sessionSnapshot is not null)
            {
                restore = _sessionSnapshot;
            }

            _sessionSnapshot = null;
            _switchedThisSession = false;
            ClearPendingLocked();
        }

        if (restore is not null)
        {
            SetDefaultSafe(restore, "restore");
        }
    }

    public static void ApplyProfile(AudioEndpointRef? target, IReadOnlyList<AudioEndpointRef>? blacklist)
    {
        lock (Gate)
        {
            ApplyProfileLocked(target, blacklist);
        }
    }

    public static void ProcessPending()
    {
        lock (Gate)
        {
            if (_pendingTarget is null || _pendingBlacklist is null)
            {
                return;
            }

            var current = AudioDeviceNative.GetDefaultOutput();
            if (current is not null && _pendingBlacklist.Contains(current.Id))
            {
                return;
            }

            ApplyTargetLocked(_pendingTarget, current, _pendingBlacklist);
        }
    }

    public static void ClearPending()
    {
        lock (Gate)
        {
            ClearPendingLocked();
        }
    }

    private static void ApplyProfileLocked(
        AudioEndpointRef? target,
        IReadOnlyList<AudioEndpointRef>? blacklist)
    {
        if (target is null || string.IsNullOrWhiteSpace(target.Id))
        {
            ClearPendingLocked();
            return;
        }

        var blacklistIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (blacklist is not null)
        {
            foreach (var device in blacklist)
            {
                if (!string.IsNullOrWhiteSpace(device.Id))
                {
                    blacklistIds.Add(device.Id);
                }
            }
        }

        var current = AudioDeviceNative.GetDefaultOutput();

        if (current is not null && blacklistIds.Contains(current.Id))
        {
            _pendingTarget = target;
            _pendingBlacklist = blacklistIds;
            _pendingLogged = true;
            AppLogger.Info(
                $"Audio switch deferred: blacklisted device '{DeviceName(current)}' is the current output.");
            return;
        }

        ClearPendingLocked();
        ApplyTargetLocked(target, current, blacklistIds);
    }

    private static void ApplyTargetLocked(
        AudioEndpointRef target,
        AudioEndpointRef? current,
        HashSet<string>? blacklist)
    {
        if (current is not null &&
            string.Equals(current.Id, target.Id, StringComparison.OrdinalIgnoreCase))
        {
            ClearPendingLocked();
            return;
        }

        var state = AudioDeviceNative.GetDeviceState(target.Id);
        if (state != AudioDeviceState.Active)
        {
            if (!_pendingLogged)
            {
                _pendingLogged = true;
                AppLogger.Info(
                    $"Audio device '{DeviceName(target)}' is not available yet - retrying later.");
            }

            _pendingTarget = target;
            _pendingBlacklist = blacklist ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return;
        }

        if (AudioDeviceNative.SetDefaultDevice(target.Id, out var error))
        {
            _switchedThisSession = true;
            ClearPendingLocked();
            AppLogger.Info($"Audio output switched to '{DeviceName(target)}'.");
        }
        else
        {
            if (!_pendingLogged)
            {
                _pendingLogged = true;
                AppLogger.Warn(
                    $"Failed to switch audio output to '{DeviceName(target)}' ({error}).");
            }

            _pendingTarget = target;
            _pendingBlacklist = blacklist ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SetDefaultSafe(AudioEndpointRef device, string reason)
    {
        var state = AudioDeviceNative.GetDeviceState(device.Id);
        if (state != AudioDeviceState.Active)
        {
            AppLogger.Warn(
                $"Cannot {reason} audio device '{DeviceName(device)}': it is not available.");
            return;
        }

        if (AudioDeviceNative.SetDefaultDevice(device.Id, out var error))
        {
            AppLogger.Info($"Audio output {reason}: '{DeviceName(device)}'.");
        }
        else
        {
            AppLogger.Warn($"Failed to {reason} audio device '{DeviceName(device)}' ({error}).");
        }
    }

    private static void ClearPendingLocked()
    {
        _pendingTarget = null;
        _pendingBlacklist = null;
        _pendingLogged = false;
    }

    private static string DeviceName(AudioEndpointRef device) =>
        string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name;
}
