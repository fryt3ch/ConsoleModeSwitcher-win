namespace ConsoleModeSwitcher.Services;

public static class AppPaths
{
    public static string BaseDir => AppContext.BaseDirectory;

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ConsoleModeSwitcher");

    public static string ConfigPath => Path.Combine(Root, "config.json");
    public static string ProfilesDir => Path.Combine(Root, "profiles");
    public static string LogDirectory => Path.Combine(Root, "logs");
    public static string LogPath => Path.Combine(LogDirectory, "app.log");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(LogDirectory);
    }
}
