using System.Diagnostics;

namespace ConsoleModeSwitcher.Services;

public static class MonitorSwitcherRunner
{
    public static async Task<bool> LoadProfileAsync(
        string toolPath,
        string profilesDir,
        string profileName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var profilePath = Path.Combine(profilesDir, profileName + ".xml");
            if (!File.Exists(profilePath))
            {
                AppLogger.Warn($"Monitor profile not found: {profilePath}");
                return false;
            }

            var exe = AppPaths.ResolveRelative(toolPath);
            if (!File.Exists(exe))
            {
                AppLogger.Warn($"MonitorSwitcher executable not found: {exe}");
                return false;
            }

            var startInfo = new ProcessStartInfo(exe, $"-load:\"{profilePath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppPaths.BaseDir,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                AppLogger.Warn("Failed to start MonitorSwitcher.");
                return false;
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            AppLogger.Info($"Loaded monitor profile '{profileName}' (exit code {process.ExitCode}).");
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to load monitor profile '{profileName}'", ex);
            return false;
        }
    }

    public static void OpenSteamBigPicture()
    {
        TryStartUri("steam://open/bigpicture", "Failed to open Steam Big Picture");
    }

    public static void CloseSteamBigPicture()
    {
        TryStartUri("steam://close/bigpicture", "Failed to close Steam Big Picture");
    }

    private static void TryStartUri(string uri, string errorMessage)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            AppLogger.Info($"Started {uri}");
        }
        catch (Exception ex)
        {
            AppLogger.Error(errorMessage, ex);
        }
    }
}
