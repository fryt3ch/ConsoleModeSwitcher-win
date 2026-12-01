using Avalonia.Threading;
using ConsoleModeSwitcher.Localization;

namespace ConsoleModeSwitcher.Tray;

public sealed class TrayIconService : IDisposable
{
    private const int CommandStatus = 1;
    private const int CommandMode = 2;
    private const int CommandSettings = 3;
    private const int CommandExit = 4;

    private readonly AppHost _host;
    private readonly Win32TrayIcon _icon = new();

    private EngineState _lastState;
    private bool _disposed;

    public TrayIconService(ConsoleModeEngine engine, AppHost host)
    {
        _host = host;
        _lastState = engine.CurrentState;

        _icon.LeftClicked += OnLeftClicked;
        _icon.CommandInvoked += OnCommandInvoked;
        _icon.MenuFactory = BuildMenu;
    }

    public void Initialize()
    {
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        _icon.Show(BuildTooltip());
        AppLogger.Info("Tray icon created.");
    }

    public void UpdateState(EngineState state)
    {
        _lastState = state;
        _icon.UpdateTooltip(BuildTooltip());
    }

    public void RefreshLocalization()
    {
        _icon.UpdateTooltip(BuildTooltip());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;

        _icon.LeftClicked -= OnLeftClicked;
        _icon.CommandInvoked -= OnCommandInvoked;
        _icon.Dispose();
    }

    private void OnLeftClicked()
    {
        Dispatcher.UIThread.Post(_host.ToggleSettingsWindow);
    }

    private void OnCommandInvoked(int commandId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (commandId)
            {
                case CommandStatus:
                    _ = _host.ToggleMonitoringAsync();
                    break;
                case CommandMode:
                    _ = _host.SwitchModeAsync();
                    break;
                case CommandSettings:
                    _host.OpenSettings();
                    break;
                case CommandExit:
                    _ = _host.ExitAsync();
                    break;
            }
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(RefreshLocalization);
    }

    private IReadOnlyList<Win32TrayMenuEntry> BuildMenu()
    {
        var loc = Localizer.Instance;

        return
        [
            new Win32TrayMenuEntry(
                $"{loc["StatusLabel"]}: {(_lastState.MonitoringEnabled ? loc["Enabled"] : loc["Disabled"])}",
                CommandStatus,
                IsChecked: _lastState.MonitoringEnabled),
            new Win32TrayMenuEntry(
                _lastState.IsConsole ? loc["GoDesktop"] : loc["GoConsole"],
                CommandMode),
            new Win32TrayMenuEntry(string.Empty, 0, IsSeparator: true),
            new Win32TrayMenuEntry(loc["Settings"], CommandSettings),
            new Win32TrayMenuEntry(loc["Exit"], CommandExit),
        ];
    }

    private string BuildTooltip()
    {
        var loc = Localizer.Instance;

        var status = !_lastState.MonitoringEnabled
            ? loc["Disabled"]
            : _lastState.GameProfile is not null
                ? Localizer.Format("StatusGame", _lastState.GameProfile)
                : _lastState.IsConsole
                    ? loc["ModeConsole"]
                    : loc["ModeDesktop"];

        return $"{loc["AppName"]}{Environment.NewLine}{status}";
    }
}
