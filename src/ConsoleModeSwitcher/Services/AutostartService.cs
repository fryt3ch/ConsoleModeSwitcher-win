using Microsoft.Win32;

namespace ConsoleModeSwitcher.Services;

public static class AutostartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ConsoleModeSwitcher";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read autostart state", ex);
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                throw new InvalidOperationException("Unable to open HKCU Run key.");
            }

            if (enabled)
            {
                var exe = Environment.ProcessPath
                    ?? throw new InvalidOperationException("Cannot determine executable path.");
                key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
                AppLogger.Info($"Autostart enabled: {exe}");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                AppLogger.Info("Autostart disabled");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to set autostart to {enabled}", ex);
            throw;
        }
    }
}
