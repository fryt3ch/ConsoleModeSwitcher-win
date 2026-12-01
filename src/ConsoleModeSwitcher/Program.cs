using System;
using System.Threading;
using Avalonia;

namespace ConsoleModeSwitcher;

internal static class Program
{
    private static Mutex? _instanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        _instanceMutex = new Mutex(true, @"Local\ConsoleModeSwitcher.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            var hidden = args.Any(argument =>
                string.Equals(argument, "--hidden", StringComparison.OrdinalIgnoreCase));

            if (!hidden)
            {
                _ = SingleInstanceActivation.TrySignal();
            }

            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
