using System.Diagnostics;

namespace ConsoleModeSwitcher.Services;

public enum EngineMode
{
    Desktop,
    Console,
}

public sealed record EngineState(
    bool MonitoringEnabled,
    EngineMode Mode,
    string? GameProfile,
    string? GameKey)
{
    public bool IsConsole => Mode == EngineMode.Console;
}

public sealed class ConsoleModeEngine : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _appIdRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _processRules = new(StringComparer.OrdinalIgnoreCase);

    private AppSettings _settings;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private EngineMode _mode = EngineMode.Desktop;
    private bool _monitoringEnabled;
    private string? _activeGameProfile;
    private string? _activeGameProfileName;
    private string? _activeGameKey;
    private bool _bigPictureSeen;
    private bool _manualOverride;
    private bool _announcedController;
    private DateTime? _disconnectStart;
    private DateTime? _winHoldStart;
    private DateTime _lastConsoleAttempt = DateTime.MinValue;
    private int _winLastShown = -1;
    private DisplayProfileFile? _desktopProfileSnapshot;
    private bool _consoleProfileMissingWarned;
    private CancellationTokenSource? _steamHideCts;

    private EngineState _state;
    private bool _disposed;

    public ConsoleModeEngine(AppSettings settings, Dictionary<string, string> rules)
    {
        _settings = settings;
        _monitoringEnabled = settings.MonitoringEnabled;
        BuildRuleIndex(rules);
        _state = new EngineState(_monitoringEnabled, EngineMode.Desktop, null, null);
    }

    public event Action<EngineState>? StateChanged;

    public EngineState CurrentState => _state;

    public void Start()
    {
        if (_loopTask is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        AppLogger.Info("Engine started.");
        _loopTask = Task.Run(() => LoopAsync(token), token);
        PublishState();
    }

    public async Task StopAsync()
    {
        if (_cts is null)
        {
            return;
        }

        AppLogger.Info("Engine stopping.");
        CancelSteamHide();
        _cts.Cancel();

        try
        {
            if (_loopTask is not null)
            {
                await _loopTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // expected
        }
        catch (Exception ex)
        {
            AppLogger.Error("Engine loop stopped with an error", ex);
        }
        finally
        {
            _loopTask = null;
            _cts.Dispose();
            _cts = null;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_mode == EngineMode.Console)
            {
                await EnterDesktopCoreAsync("shutdown", CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        AppLogger.Info("Engine stopped.");
    }

    public async Task RestartAsync(AppSettings settings, Dictionary<string, string> rules)
    {
        await StopAsync().ConfigureAwait(false);

        _settings = settings;
        _monitoringEnabled = settings.MonitoringEnabled;
        _mode = EngineMode.Desktop;
        _activeGameProfile = null;
        _activeGameProfileName = null;
        _activeGameKey = null;
        _bigPictureSeen = false;
        _manualOverride = false;
        _announcedController = false;
        _disconnectStart = null;
        _winHoldStart = null;
        _winLastShown = -1;
        _desktopProfileSnapshot = null;
        _consoleProfileMissingWarned = false;
        CancelSteamHide();
        AudioSwitchService.ClearPending();
        BuildRuleIndex(rules);

        Start();
    }

    public async Task UpdateSettingsAsync(AppSettings settings, Dictionary<string, string> rules)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _settings = settings;
            _monitoringEnabled = settings.MonitoringEnabled;
            _consoleProfileMissingWarned = false;
            BuildRuleIndex(rules);
        }
        finally
        {
            _gate.Release();
        }

        PublishState();
    }

    public async Task UpdateRulesAsync(Dictionary<string, string> rules)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            BuildRuleIndex(rules);
        }
        finally
        {
            _gate.Release();
        }

        AppLogger.Info("Game profile rules updated.");
    }

    public async Task SetMonitoringEnabledAsync(bool enabled)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_monitoringEnabled == enabled)
            {
                return;
            }

            _monitoringEnabled = enabled;
            _disconnectStart = null;
            _winHoldStart = null;
            _winLastShown = -1;
            _announcedController = false;
            _manualOverride = false;
            _consoleProfileMissingWarned = false;

            if (!enabled && _mode == EngineMode.Console)
            {
                await EnterDesktopCoreAsync("monitoring disabled", CancellationToken.None).ConfigureAwait(false);
            }

            AppLogger.Info(enabled ? "Monitoring enabled." : "Monitoring disabled.");
        }
        finally
        {
            _gate.Release();
        }

        PublishState();
    }

    public async Task SwitchModeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_mode == EngineMode.Console)
            {
                await EnterDesktopCoreAsync("manual switch", CancellationToken.None).ConfigureAwait(false);
                _manualOverride = true;
            }
            else
            {
                _lastConsoleAttempt = DateTime.Now;
                var entered = await EnterConsoleCoreAsync("manual switch", CancellationToken.None).ConfigureAwait(false);
                _manualOverride = !entered;
            }
        }
        finally
        {
            _gate.Release();
        }

        PublishState();
    }

    private void BuildRuleIndex(Dictionary<string, string> rules)
    {
        _appIdRules.Clear();
        _processRules.Clear();

        foreach (var pair in rules)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
            {
                continue;
            }

            if (pair.Key.StartsWith("appid:", StringComparison.OrdinalIgnoreCase))
            {
                var id = pair.Key["appid:".Length..].Trim();
                if (id.Length > 0)
                {
                    _appIdRules[id] = pair.Value.Trim();
                }
            }
            else
            {
                var name = pair.Key.Trim();
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^4];
                }

                if (name.Length > 0)
                {
                    _processRules[name] = pair.Value.Trim();
                }
            }
        }
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        var tick = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (_monitoringEnabled)
                    {
                        await TickAsync(heavy: tick % 5 == 0, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _gate.Release();
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Engine tick failed", ex);
                try
                {
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            tick++;
        }
    }

    private async Task TickAsync(bool heavy, CancellationToken cancellationToken)
    {
        if (heavy)
        {
            await UpdateGameProfileStateAsync(cancellationToken).ConfigureAwait(false);

            if (_mode == EngineMode.Console)
            {
                AudioSwitchService.ProcessPending();
            }
        }

        var winHeld = NativeKeys.IsWinHeld();

        if (winHeld && _mode == EngineMode.Console)
        {
            if (_winHoldStart is null)
            {
                _winHoldStart = DateTime.Now;
                _winLastShown = -1;
                AppLogger.Info($"Win key held - release after {_settings.WinHoldSeconds}s to exit Console Mode.");
            }
            else
            {
                var remaining = _settings.WinHoldSeconds - (int)Math.Floor((DateTime.Now - _winHoldStart.Value).TotalSeconds);
                if (remaining != _winLastShown && remaining > 0)
                {
                    _winLastShown = remaining;
                    AppLogger.Info($"Win override in {remaining}...");
                }
            }
        }
        else if (_winHoldStart is not null)
        {
            var heldFor = Math.Round((DateTime.Now - _winHoldStart.Value).TotalSeconds, 1);
            if (heldFor < _settings.WinHoldSeconds)
            {
                AppLogger.Info($"Win released after {heldFor}s - cancelled.");
            }

            _winHoldStart = null;
            _winLastShown = -1;
        }

        if (_mode == EngineMode.Console &&
            _winHoldStart is not null &&
            (DateTime.Now - _winHoldStart.Value).TotalSeconds >= _settings.WinHoldSeconds)
        {
            AppLogger.Info("Win override triggered - exiting Console Mode.");
            await EnterDesktopCoreAsync("win override", cancellationToken).ConfigureAwait(false);
            _manualOverride = true;
            _winHoldStart = null;
            _winLastShown = -1;
            PublishState();
        }

        if (_settings.RequireSteam && _mode == EngineMode.Console)
        {
            if (RuntimeChecks.IsSteamBigPictureRunning())
            {
                _bigPictureSeen = true;
            }
            else if (_bigPictureSeen || !RuntimeChecks.IsSteamRunning())
            {
                AppLogger.Info("Steam / Big Picture closed - switching to Desktop Mode.");
                await EnterDesktopCoreAsync("steam closed", cancellationToken).ConfigureAwait(false);
                _bigPictureSeen = false;
                _manualOverride = false;
                PublishState();
            }
        }

        var connected = XInput.IsControllerConnected();

        if (_manualOverride)
        {
            if (!connected)
            {
                AppLogger.Info("Manual override cleared - ready for next connect.");
                _manualOverride = false;
            }
            else if (XInput.IsGuideButtonPressed())
            {
                AppLogger.Info("Guide button detected - entering Console Mode.");
                if (await TryEnterConsoleAsync("guide", cancellationToken).ConfigureAwait(false))
                {
                    _disconnectStart = null;
                    _manualOverride = false;
                }
            }

            return;
        }

        if (connected)
        {
            if (_disconnectStart is not null)
            {
                var wasGone = Math.Round((DateTime.Now - _disconnectStart.Value).TotalSeconds, 0);
                AppLogger.Info($"Controller reconnected after {wasGone}s.");
                _disconnectStart = null;
                _announcedController = false;
            }

            if (!_announcedController)
            {
                AppLogger.Info(_settings.AutoSwitch
                    ? "Controller detected - entering Console Mode."
                    : "Controller detected - press Guide button to enter Console Mode.");
                _announcedController = true;
            }

            if (_mode != EngineMode.Console)
            {
                if (_settings.AutoSwitch)
                {
                    await TryEnterConsoleAsync("auto", cancellationToken).ConfigureAwait(false);
                }
                else if (XInput.IsGuideButtonPressed())
                {
                    AppLogger.Info("Guide button detected - entering Console Mode.");
                    await TryEnterConsoleAsync("guide", cancellationToken).ConfigureAwait(false);
                }
            }
        }
        else
        {
            _announcedController = false;
            _consoleProfileMissingWarned = false;

            if (_mode == EngineMode.Console)
            {
                if (_disconnectStart is null)
                {
                    _disconnectStart = DateTime.Now;
                    AppLogger.Info($"Controller disconnected - waiting {_settings.GracePeriodSeconds}s before switching...");
                }
                else if ((DateTime.Now - _disconnectStart.Value).TotalSeconds >= _settings.GracePeriodSeconds)
                {
                    AppLogger.Info("Grace period expired - switching to Desktop Mode.");
                    await EnterDesktopCoreAsync("grace period", cancellationToken).ConfigureAwait(false);
                    _disconnectStart = null;
                    _announcedController = false;
                    PublishState();
                }
            }
        }
    }

    private async Task UpdateGameProfileStateAsync(CancellationToken cancellationToken)
    {
        if (_mode != EngineMode.Console)
        {
            if (_activeGameProfile is not null)
            {
                _activeGameProfile = null;
                _activeGameProfileName = null;
                _activeGameKey = null;
                PublishState();
            }

            return;
        }

        var target = GetActiveGameTarget();

        if (target is not null)
        {
            if (string.Equals(_activeGameKey, target.Value.Key, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(_activeGameProfile, target.Value.Profile, StringComparison.OrdinalIgnoreCase))
            {
                _activeGameKey = target.Value.Key;
                PublishState();
                return;
            }

            var profileName = ProfileDisplayName(target.Value.Profile);

            if (!DisplayProfileStore.Exists(target.Value.Profile))
            {
                AppLogger.Warn($"Game profile not found: {profileName}");
                _activeGameProfile = target.Value.Profile;
                _activeGameProfileName = profileName;
                _activeGameKey = target.Value.Key;
                PublishState();
                return;
            }

            AppLogger.Info($"Game detected: {target.Value.Key} - applying profile {profileName}.");
            if (!DisplayProfileStore.TryApply(target.Value.Profile, out var gameProfileError))
            {
                AppLogger.Warn($"Failed to apply game profile '{profileName}': {gameProfileError}");
            }

            await DelayAsync(1000, cancellationToken).ConfigureAwait(false);
            _activeGameProfile = target.Value.Profile;
            _activeGameProfileName = profileName;
            _activeGameKey = target.Value.Key;
            PublishState();
        }
        else if (_activeGameProfile is not null)
        {
            var consoleProfileName = ProfileDisplayName(_settings.ConsoleMode);
            AppLogger.Info($"Game exited - restoring profile {consoleProfileName}.");
            if (!DisplayProfileStore.TryApply(_settings.ConsoleMode, out var restoreError))
            {
                AppLogger.Warn($"Failed to restore console profile '{consoleProfileName}': {restoreError}");
            }

            await DelayAsync(1000, cancellationToken).ConfigureAwait(false);
            _activeGameProfile = null;
            _activeGameProfileName = null;
            _activeGameKey = null;
            PublishState();
        }
    }

    private (string Key, string Profile)? GetActiveGameTarget()
    {
        var appId = SteamGameScanner.GetRunningAppId();
        if (appId > 0)
        {
            var key = appId.ToString();
            if (_appIdRules.TryGetValue(key, out var profile))
            {
                return ($"appid:{key}", profile);
            }
        }

        foreach (var pair in _processRules)
        {
            if (!RuntimeChecks.IsProcessRunning(pair.Key))
            {
                continue;
            }

            return (pair.Key, pair.Value);
        }

        return null;
    }

    private async Task<bool> TryEnterConsoleAsync(string reason, CancellationToken cancellationToken)
    {
        if ((DateTime.Now - _lastConsoleAttempt).TotalSeconds < 3)
        {
            return false;
        }

        _lastConsoleAttempt = DateTime.Now;
        return await EnterConsoleCoreAsync(reason, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> EnterConsoleCoreAsync(string reason, CancellationToken cancellationToken)
    {
        AppLogger.Info($"Entering Console Mode ({reason}).");
        CancelSteamHide();
        _bigPictureSeen = false;
        _activeGameProfile = null;
        _activeGameProfileName = null;
        _activeGameKey = null;

        if (string.IsNullOrWhiteSpace(_settings.ConsoleMode))
        {
            if (!_consoleProfileMissingWarned)
            {
                _consoleProfileMissingWarned = true;
                AppLogger.Warn("Console Mode is blocked: no console profile is assigned. Select one on the Profiles tab.");
            }

            return false;
        }

        _consoleProfileMissingWarned = false;

        if (!DisplayProfileStore.Exists(_settings.ConsoleMode))
        {
            AppLogger.Warn($"Console mode profile not found: {ProfileDisplayName(_settings.ConsoleMode)}. Create it on the Profiles tab.");
            return false;
        }

        if (_settings.RequireSteam && !RuntimeChecks.IsSteamRunning())
        {
            AppLogger.Warn("Steam is not running - Console Mode blocked (RequireSteam).");
            return false;
        }

        var desktopRefreshed = DisplayProfileStore.RefreshDesktopProfile(_settings, out var desktopSnapshot);
        if (desktopSnapshot is not null)
        {
            _desktopProfileSnapshot = desktopSnapshot;
        }

        if (!desktopRefreshed && !DisplayProfileStore.Exists(DisplayProfileStore.DesktopProfileId))
        {
            AppLogger.Warn("Console Mode is blocked: the current desktop layout could not be saved and no Desktop profile exists.");
            return false;
        }

        AudioSwitchService.BeginSession();

        if (_settings.TVControl)
        {
            var ha = new HomeAssistantClient(_settings);

            if (await ha.TurnOnAsync(_settings.TVEntity).ConfigureAwait(false))
            {
                await DelayAsync(_settings.TVStartupSeconds * 1000, cancellationToken).ConfigureAwait(false);
                AppLogger.Info("TV ready.");
            }
            else
            {
                AppLogger.Warn("Failed to turn on TV - continuing.");
            }

            if (!string.IsNullOrWhiteSpace(_settings.TVSource))
            {
                var switched = await ha.SelectSourceAsync(_settings.TVEntity, _settings.TVSource).ConfigureAwait(false);
                if (!switched && !string.IsNullOrWhiteSpace(_settings.TVHdmiUri))
                {
                    AppLogger.Info("select_source failed, trying play_media...");
                    switched = await ha.PlayMediaAsync(_settings.TVEntity, _settings.TVHdmiUri).ConfigureAwait(false);
                }

                if (!switched)
                {
                    AppLogger.Warn("HDMI switch failed - switch manually.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(_settings.TVHdmiUri))
            {
                var switched = await ha.PlayMediaAsync(_settings.TVEntity, _settings.TVHdmiUri).ConfigureAwait(false);
                if (!switched)
                {
                    AppLogger.Warn("HDMI switch failed - switch manually.");
                }
            }
        }

        var consoleProfileName = ProfileDisplayName(_settings.ConsoleMode);
        AppLogger.Info($"Applying profile: {consoleProfileName}");
        if (!DisplayProfileStore.TryApply(_settings.ConsoleMode, out var consoleProfileError))
        {
            AppLogger.Warn($"Failed to apply console profile '{consoleProfileName}': {consoleProfileError}");
            return false;
        }

        await DelayAsync(1000, cancellationToken).ConfigureAwait(false);

        AppLogger.Info("Launching Steam Big Picture...");
        SteamLauncher.OpenBigPicture();

        _mode = EngineMode.Console;
        PublishState();
        AppLogger.Info("Console Mode enabled.");
        return true;
    }

    private async Task EnterDesktopCoreAsync(string reason, CancellationToken cancellationToken)
    {
        AppLogger.Info($"Entering Desktop Mode ({reason}).");
        _activeGameProfile = null;
        _activeGameProfileName = null;
        _activeGameKey = null;
        _bigPictureSeen = false;

        if (RuntimeChecks.IsSteamBigPictureRunning())
        {
            AppLogger.Info("Closing Steam Big Picture...");
            SteamLauncher.CloseBigPicture();
        }

        if (_settings.HideSteamOnDesktopExit)
        {
            CancelSteamHide();
            _steamHideCts = new CancellationTokenSource();
            _ = SteamWindowService.HideMainWindowWhenReadyAsync(
                TimeSpan.FromSeconds(6),
                _steamHideCts.Token);
        }
        else
        {
            CancelSteamHide();
        }

        if (_settings.TVControl)
        {
            var ha = new HomeAssistantClient(_settings);

            if (_settings.TVAutoHome)
            {
                if (!await ha.SendRemoteHomeAsync(_settings.TVEntity).ConfigureAwait(false))
                {
                    AppLogger.Warn("send_command failed - skipping home screen.");
                }
            }

            if (_settings.TVAutoOff)
            {
                await ha.TurnOffAsync(_settings.TVEntity).ConfigureAwait(false);
            }
        }

        var desktopProfileName = ProfileDisplayName(_settings.DesktopMode);
        AppLogger.Info($"Applying profile: {desktopProfileName}");
        var desktopApplied = DisplayProfileStore.TryApply(_settings.DesktopMode, out var desktopProfileError);

        if (!desktopApplied && _desktopProfileSnapshot is not null)
        {
            AppLogger.Warn($"Desktop profile '{desktopProfileName}' is unavailable ({desktopProfileError}) - restoring from the last captured layout.");
            if (DisplayProfileStore.TryRestoreDesktopProfile(_desktopProfileSnapshot, out var restoreError))
            {
                desktopApplied = true;
            }
            else
            {
                desktopProfileError = restoreError;
            }
        }

        if (!desktopApplied)
        {
            AppLogger.Warn($"Failed to apply desktop profile '{desktopProfileName}': {desktopProfileError}");
        }

        AudioSwitchService.EndSession();

        await DelayAsync(1000, cancellationToken).ConfigureAwait(false);

        _mode = EngineMode.Desktop;
        PublishState();
        AppLogger.Info("Desktop Mode enabled.");
    }

    private void CancelSteamHide()
    {
        _steamHideCts?.Cancel();
        _steamHideCts?.Dispose();
        _steamHideCts = null;
    }

    private static async Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        if (milliseconds <= 0)
        {
            return;
        }

        await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
    }

    private static string ProfileDisplayName(string reference) =>
        DisplayProfileStore.GetDisplayName(reference) ?? reference;

    private void PublishState()
    {
        var state = new EngineState(_monitoringEnabled, _mode, _activeGameProfileName, _activeGameKey);
        if (state == _state)
        {
            return;
        }

        _state = state;
        try
        {
            StateChanged?.Invoke(state);
        }
        catch (Exception ex)
        {
            AppLogger.Error("StateChanged handler failed", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}

internal static class RuntimeChecks
{
    public static bool IsProcessRunning(string processName)
    {
        var processes = GetProcesses(processName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            Dispose(processes);
        }
    }

    public static bool IsSteamRunning() => IsProcessRunning("steam");

    public static bool IsSteamBigPictureRunning()
    {
        var processes = GetProcesses("steamwebhelper");
        try
        {
            return processes.Any(process =>
            {
                try
                {
                    return process.MainWindowTitle.Contains("Big Picture", StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            });
        }
        finally
        {
            Dispose(processes);
        }
    }

    private static Process[] GetProcesses(string name)
    {
        try
        {
            return Process.GetProcessesByName(name);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to enumerate process '{name}'", ex);
            return Array.Empty<Process>();
        }
    }

    private static void Dispose(IEnumerable<Process> processes)
    {
        foreach (var process in processes)
        {
            process.Dispose();
        }
    }
}
