namespace ConsoleModeSwitcher.Services;

public static class AppPaths
{
    public static string BaseDir => AppContext.BaseDirectory;

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ConsoleModeSwitcher");

    public static string ConfigPath => Path.Combine(Root, "config.json");
    public static string GameProfilesPath => Path.Combine(Root, "GameProfiles.json");
    public static string LogDirectory => Path.Combine(Root, "logs");
    public static string LogPath => Path.Combine(LogDirectory, "app.log");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogDirectory);
    }

    public static string ResolveRelative(string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(BaseDir, path));

    public static string? FindLegacyGameProfiles()
    {
        var candidates = new[]
        {
            Path.Combine(BaseDir, "GameProfiles.json"),
            Path.Combine(Environment.CurrentDirectory, "GameProfiles.json"),
            Path.GetFullPath(Path.Combine(BaseDir, "..", "..", "..", "..", "GameProfiles.json")),
        };

        return candidates.FirstOrDefault(File.Exists);
    }
}
