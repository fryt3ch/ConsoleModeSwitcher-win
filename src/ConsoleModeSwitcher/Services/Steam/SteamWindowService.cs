using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ConsoleModeSwitcher.Services;

public static class SteamWindowService
{
    private const int SwHide = 0;

    public static async Task HideMainWindowWhenReadyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            var deadline = DateTime.UtcNow + timeout;
            var waitedForBigPicture = false;

            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (RuntimeChecks.IsSteamBigPictureRunning())
                {
                    waitedForBigPicture = true;
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!RuntimeChecks.IsSteamRunning())
                {
                    return;
                }

                if (TryHideMainWindow())
                {
                    return;
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }

            if (waitedForBigPicture)
            {
                AppLogger.Warn("Steam window was not hidden: Big Picture did not close in time.");
            }
        }
        catch (OperationCanceledException)
        {
            // Console Mode was re-entered; keep the window as is.
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to hide the Steam window", ex);
        }
    }

    private static bool TryHideMainWindow()
    {
        var steamProcessIds = new HashSet<int>();

        foreach (var name in new[] { "steam", "steamwebhelper" })
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    steamProcessIds.Add(process.Id);
                    process.Dispose();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to enumerate '{name}' processes: {ex.Message}");
            }
        }

        if (steamProcessIds.Count == 0)
        {
            return false;
        }

        var hidden = false;

        EnumWindowsProc callback = (window, _) =>
        {
            if (!IsWindowVisible(window))
            {
                return true;
            }

            GetWindowThreadProcessId(window, out var processId);
            if (!steamProcessIds.Contains((int)processId))
            {
                return true;
            }

            var title = GetWindowTextOf(window);
            if (string.IsNullOrWhiteSpace(title) ||
                title.Contains("Big Picture", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var className = GetClassNameOf(window);
            var isMainWindow =
                title.Equals("Steam", StringComparison.OrdinalIgnoreCase) ||
                (className.Equals("vguiPopupWindow", StringComparison.OrdinalIgnoreCase) &&
                 title.StartsWith("Steam", StringComparison.OrdinalIgnoreCase));

            if (!isMainWindow)
            {
                return true;
            }

            ShowWindow(window, SwHide);

            if (!IsWindowVisible(window))
            {
                hidden = true;
                AppLogger.Info($"Hid Steam window '{title}' ({className}).");
            }

            return true;
        };

        EnumWindows(callback, IntPtr.Zero);

        return hidden;
    }

    private static string GetWindowTextOf(IntPtr window)
    {
        var length = GetWindowTextLength(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(length + 1);
        GetWindowText(window, builder, builder.Capacity);
        return builder.ToString();
    }

    private static string GetClassNameOf(IntPtr window)
    {
        var builder = new StringBuilder(256);
        GetClassName(window, builder, builder.Capacity);
        return builder.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);
}
