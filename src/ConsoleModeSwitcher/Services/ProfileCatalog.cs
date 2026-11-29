namespace ConsoleModeSwitcher.Services;

public static class ProfileCatalog
{
    public static IReadOnlyList<string> GetProfiles(string profilesDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(profilesDir) || !Directory.Exists(profilesDir))
            {
                return Array.Empty<string>();
            }

            return Directory.EnumerateFiles(profilesDir, "*.xml", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to enumerate profiles in {profilesDir}", ex);
            return Array.Empty<string>();
        }
    }
}
