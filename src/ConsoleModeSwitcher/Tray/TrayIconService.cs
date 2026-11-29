using Avalonia.Platform;
using Avalonia.Threading;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Tray;

public sealed class TrayIconService : IDisposable
{
    private readonly ConsoleModeEngine _engine;
    private readonly AppHost _host;

    private TrayIcon? _icon;
    private NativeMenuItem? _statusItem;
    private NativeMenuItem? _modeItem;
    private NativeMenuItem? _settingsItem;
    private NativeMenuItem? _exitItem;
    private EngineState _lastState;
    private bool _disposed;

    public TrayIconService(ConsoleModeEngine engine, AppHost host)
    {
        _engine = engine;
        _host = host;
        _lastState = engine.CurrentState;
    }

    public void Initialize()
    {
        _statusItem = new NativeMenuItem
        {
            ToggleType = MenuItemToggleType.CheckBox,
            Command = new AsyncRelayCommand(_host.ToggleMonitoringAsync),
        };

        _modeItem = new NativeMenuItem
        {
            Command = new AsyncRelayCommand(_host.SwitchModeAsync),
        };

        _settingsItem = new NativeMenuItem
        {
            Command = new RelayCommand(_host.OpenSettings),
        };

        _exitItem = new NativeMenuItem
        {
            Command = new AsyncRelayCommand(_host.ExitAsync),
        };

        var menu = new NativeMenu();
        menu.Items.Add(_statusItem);
        menu.Items.Add(_modeItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_exitItem);

        _icon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ConsoleModeSwitcher/Assets/app.ico"))),
            ToolTipText = "Console Mode Switcher",
            Menu = menu,
            IsVisible = true,
            Command = new RelayCommand(_host.OpenSettings),
        };

        if (Application.Current is not null)
        {
            TrayIcon.SetIcons(Application.Current, new TrayIcons { _icon });
        }

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        ApplyTexts();
        AppLogger.Info("Tray icon created.");
    }

    public void UpdateState(EngineState state)
    {
        _lastState = state;
        ApplyTexts();
    }

    public void RefreshLocalization()
    {
        ApplyTexts();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;

        if (Application.Current is not null)
        {
            TrayIcon.SetIcons(Application.Current, null);
        }

        _icon?.Dispose();
        _icon = null;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(ApplyTexts);
    }

    private void ApplyTexts()
    {
        if (_disposed)
        {
            return;
        }

        var loc = Localizer.Instance;

        if (_statusItem is not null)
        {
            _statusItem.IsChecked = _lastState.MonitoringEnabled;
            _statusItem.Header =
                $"{loc["StatusLabel"]}: {(_lastState.MonitoringEnabled ? loc["Enabled"] : loc["Disabled"])}";
        }

        if (_modeItem is not null)
        {
            _modeItem.Header = _lastState.IsConsole ? loc["GoDesktop"] : loc["GoConsole"];
        }

        if (_settingsItem is not null)
        {
            _settingsItem.Header = loc["Settings"];
        }

        if (_exitItem is not null)
        {
            _exitItem.Header = loc["Exit"];
        }

        if (_icon is not null)
        {
            var status = !_lastState.MonitoringEnabled
                ? loc["Disabled"]
                : _lastState.GameProfile is not null
                    ? Localizer.Format("StatusGame", _lastState.GameProfile)
                    : _lastState.IsConsole
                        ? loc["ModeConsole"]
                        : loc["ModeDesktop"];

            _icon.ToolTipText = $"{loc["AppName"]} — {status}";
        }
    }
}
