using System.Diagnostics;

namespace ConsoleModeSwitcher.Services;

public static class SteamLauncher
{
    public static void OpenBigPicture() =>
        TryStartUri("steam://open/bigpicture", "Failed to open Steam Big Picture");

    public static void CloseBigPicture() =>
        TryStartUri("steam://close/bigpicture", "Failed to close Steam Big Picture");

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
