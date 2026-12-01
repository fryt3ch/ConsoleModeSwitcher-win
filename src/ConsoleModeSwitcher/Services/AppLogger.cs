namespace ConsoleModeSwitcher.Services;

public static class AppLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private const int MaxRecentLines = 2000;

    private static readonly object Gate = new();
    private static readonly object BufferGate = new();
    private static readonly Queue<string> RecentLines = new();

    static AppLogger()
    {
        try
        {
            SeedFromFile();
        }
        catch
        {
            // Logging must never crash the application.
        }
    }

    public static event Action<string>? LineWritten;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? exception = null)
    {
        if (exception is null)
        {
            Write("ERROR", message);
            return;
        }

        Write("ERROR", $"{message}: {exception.GetType().Name}: {exception.Message}{Environment.NewLine}{exception}");
    }

    public static void Error(Exception exception, string? message = null) =>
        Error(message ?? "Unhandled error", exception);

    public static IReadOnlyList<string> GetRecentLines(int maxLines = 500)
    {
        lock (BufferGate)
        {
            return RecentLines.TakeLast(Math.Max(0, maxLines)).ToArray();
        }
    }

    private static void SeedFromFile()
    {
        if (!File.Exists(AppPaths.LogPath))
        {
            return;
        }

        var lines = File.ReadLines(AppPaths.LogPath)
            .TakeLast(MaxRecentLines)
            .ToArray();

        lock (BufferGate)
        {
            RecentLines.Clear();
            foreach (var line in lines)
            {
                RecentLines.Enqueue(line);
            }
        }
    }

    private static void Write(string level, string message)
    {
        string? line = null;

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                RotateIfNeeded();

                line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
                File.AppendAllText(AppPaths.LogPath, line + Environment.NewLine);
                Remember(line);
            }

            if (line is not null)
            {
                Notify(line);
            }
        }
        catch
        {
            // Logging must never crash the application.
        }
    }

    private static void Remember(string line)
    {
        lock (BufferGate)
        {
            RecentLines.Enqueue(line);
            while (RecentLines.Count > MaxRecentLines)
            {
                RecentLines.Dequeue();
            }
        }
    }

    private static void Notify(string line)
    {
        try
        {
            LineWritten?.Invoke(line);
        }
        catch
        {
            // A log viewer must never break logging.
        }
    }

    private static void RotateIfNeeded()
    {
        var file = new FileInfo(AppPaths.LogPath);
        if (!file.Exists || file.Length < MaxLogBytes)
        {
            return;
        }

        var backup = Path.Combine(AppPaths.LogDirectory, "app.old.log");
        File.Copy(AppPaths.LogPath, backup, overwrite: true);
        File.WriteAllText(AppPaths.LogPath, string.Empty);
    }
}
