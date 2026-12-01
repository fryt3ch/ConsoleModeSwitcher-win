using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace ConsoleModeSwitcher;

public sealed partial class App : Application
{
    private AppHost? _host;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            try
            {
                _host = new AppHost(desktop);
                _host.Initialize();

                var hidden = Environment.GetCommandLineArgs()
                    .Any(argument => string.Equals(argument, "--hidden", StringComparison.OrdinalIgnoreCase));

                if (!hidden)
                {
                    _host.OpenSettings();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Startup failed", ex);
                desktop.Shutdown();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
