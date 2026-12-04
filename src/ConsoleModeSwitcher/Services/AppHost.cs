using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConsoleModeSwitcher.Localization;
using ConsoleModeSwitcher.Tray;
using ConsoleModeSwitcher.Views;

namespace ConsoleModeSwitcher.Services;

public sealed class AppHost : IEngineStatusProvider
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;

    private AppSettings _settings = new();
    private ConsoleModeEngine? _engine;
    private TrayIconService? _tray;
    private SettingsWindow? _settingsWindow;
    private EventWaitHandle? _activationEvent;
    private Thread? _activationThread;

    public AppHost(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
    }

    public EngineState CurrentState =>
        _engine?.CurrentState ?? new EngineState(false, EngineMode.Desktop, null, null);

    public event Action<EngineState>? StateChanged;

    public void Initialize()
    {
        AppPaths.EnsureCreated();
        _settings = SettingsStore.Load();
        AutostartService.EnsureHiddenArgument();
        Localizer.Instance.SetLanguage(_settings.Language);
        ThemeService.Apply(_settings.Theme);
        AppLogger.Info($"UI language: {Localizer.Instance.Language}, theme: {_settings.Theme}.");

        var disableBigPictureIntro = _settings.DisableBigPictureIntro;
        _ = Task.Run(() => SteamIntroService.ApplyStartupState(disableBigPictureIntro));

        DisplayProfileStore.MigrateLegacyProfiles();

        var settingsChanged = DisplayProfileStore.EnsureDesktopProfile(_settings);
        if (DisplayProfileStore.NormalizeSettingsReferences(_settings))
        {
            settingsChanged = true;
        }

        if (settingsChanged)
        {
            SettingsStore.Save(_settings);
        }

        DisplayProfileStore.LockDesktopProfile();

        var willEnterConsole =
            _settings.MonitoringEnabled &&
            _settings.AutoSwitch &&
            DisplayProfileStore.Exists(_settings.ConsoleMode) &&
            XInput.IsControllerConnected();
        if (_settings.ApplyDesktopOnStart && !willEnterConsole)
        {
            _ = Task.Run(() =>
            {
                if (DisplayProfileStore.ApplyDesktopIfNeeded(out var error))
                {
                    AppLogger.Info("Applied Desktop profile on startup.");
                }
                else if (!string.IsNullOrWhiteSpace(error) &&
                         !string.Equals(error, "ProfileNotFound", StringComparison.Ordinal))
                {
                    AppLogger.Warn($"Failed to apply Desktop profile on startup: {error}");
                }
            });
        }

        _engine = new ConsoleModeEngine(_settings, _settings.GameProfiles);
        _engine.StateChanged += OnEngineStateChanged;

        _tray = new TrayIconService(_engine, this);
        _tray.Initialize();

        _engine.Start();
        StartActivationListener();
        AppLogger.Info("Console Mode Switcher started.");
    }

    private void StartActivationListener()
    {
        try
        {
            var activationEvent = new EventWaitHandle(
                false,
                EventResetMode.AutoReset,
                SingleInstanceActivation.EventName);
            _activationEvent = activationEvent;

            _activationThread = new Thread(() =>
            {
                while (true)
                {
                    activationEvent.WaitOne();
                    Dispatcher.UIThread.Post(OpenSettings);
                }
            })
            {
                IsBackground = true,
                Name = "Settings activation listener",
            };

            _activationThread.Start();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to start settings activation listener", ex);
        }
    }

    public void OpenSettings()
    {
        try
        {
            if (_settingsWindow is null)
            {
                CreateSettingsWindow();
                return;
            }

            ShowSettingsWindow(_settingsWindow);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to open settings window", ex);
        }
    }

    public void ToggleSettingsWindow()
    {
        try
        {
            if (_settingsWindow is null)
            {
                CreateSettingsWindow();
                return;
            }

            if (_settingsWindow.IsVisible && _settingsWindow.WindowState != WindowState.Minimized)
            {
                _settingsWindow.Hide();
                return;
            }

            ShowSettingsWindow(_settingsWindow);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to toggle settings window", ex);
        }
    }

    private void CreateSettingsWindow()
    {
        var window = new SettingsWindow(
            _settings.Clone(),
            ApplySettingsAsync,
            SetLanguageAsync,
            SetThemeAsync,
            ToggleMonitoringAsync,
            SaveGameRulesAsync,
            SetSteamIntroAsync,
            this);

        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
        BringToFront(window);
    }

    private static void ShowSettingsWindow(SettingsWindow window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        BringToFront(window);
    }

    private static void BringToFront(SettingsWindow window)
    {
        window.Topmost = true;
        window.Activate();
        Dispatcher.UIThread.Post(() => window.Topmost = false);
    }

    public async Task ApplySettingsAsync(AppSettings settings, bool autostart)
    {
        if (autostart != AutostartService.IsEnabled())
        {
            AutostartService.SetEnabled(autostart);
        }

        if (_engine is not null)
        {
            settings.MonitoringEnabled = _engine.CurrentState.MonitoringEnabled;
        }

        SettingsStore.Save(settings);
        _settings = settings;

        ThemeService.Apply(settings.Theme);

        var language = Localizer.Normalize(settings.Language);
        if (!string.Equals(Localizer.Instance.Language, language, StringComparison.Ordinal))
        {
            Localizer.Instance.SetLanguage(language);
        }

        if (_engine is not null)
        {
            await _engine.UpdateSettingsAsync(settings, settings.GameProfiles).ConfigureAwait(true);
            _tray?.UpdateState(_engine.CurrentState);
        }

        AppLogger.Info("Settings applied.");
    }

    public Task<string?> SetSteamIntroAsync(bool enabled)
    {
        return Task.Run(() =>
        {
            if (SteamIntroService.TrySetEnabled(enabled, out var errorKey))
            {
                return (string?)null;
            }

            return errorKey ?? (enabled ? "SteamIntroEnableFailed" : "SteamIntroRestoreFailed");
        });
    }

    public async Task SaveGameRulesAsync(Dictionary<string, string> rules)
    {
        _settings.GameProfiles = new Dictionary<string, string>(rules, StringComparer.OrdinalIgnoreCase);

        if (_engine is not null)
        {
            await _engine.UpdateRulesAsync(_settings.GameProfiles).ConfigureAwait(true);
        }

        SettingsStore.Save(_settings);
        AppLogger.Info("Game profile rules saved.");
    }

    public Task SetLanguageAsync(string language)
    {
        language = Localizer.Normalize(language);
        _settings.Language = language;

        SettingsStore.Save(_settings);
        Localizer.Instance.SetLanguage(language);
        _tray?.RefreshLocalization();

        AppLogger.Info($"Language set to {language}.");
        return Task.CompletedTask;
    }

    public Task SetThemeAsync(string theme)
    {
        theme = ThemeService.Normalize(theme);
        _settings.Theme = theme;

        SettingsStore.Save(_settings);
        ThemeService.Apply(theme);

        AppLogger.Info($"Theme set to {theme}.");
        return Task.CompletedTask;
    }

    public async Task ToggleMonitoringAsync()
    {
        if (_engine is null)
        {
            return;
        }

        var enabled = !_engine.CurrentState.MonitoringEnabled;
        await _engine.SetMonitoringEnabledAsync(enabled).ConfigureAwait(true);

        _settings.MonitoringEnabled = enabled;
        SettingsStore.Save(_settings);
        _tray?.UpdateState(_engine.CurrentState);
    }

    public async Task SwitchModeAsync()
    {
        if (_engine is null)
        {
            return;
        }

        try
        {
            await _engine.SwitchModeAsync().ConfigureAwait(true);
            _tray?.UpdateState(_engine.CurrentState);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to switch mode", ex);
        }
    }

    public async Task ExitAsync()
    {
        AppLogger.Info("Exit requested.");
        try
        {
            if (_engine is not null)
            {
                await _engine.StopAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Error while stopping engine", ex);
        }

        DisplayProfileStore.UnlockDesktopProfile();
        _tray?.Dispose();
        _desktop.Shutdown();
    }

    private void OnEngineStateChanged(EngineState state)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _tray?.UpdateState(state);
            StateChanged?.Invoke(state);
        });
    }
}
