using System.Text.Json;

namespace ConsoleModeSwitcher.Services;

public static class GameProfilesStore
{
    public static Dictionary<string, string> LoadLegacy(string? preferredPath, out string? sourcePath)
    {
        var candidates = new List<string?>
        {
            preferredPath,
            AppPaths.GameProfilesPath,
            AppPaths.FindLegacyGameProfiles(),
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !seen.Add(candidate) || !File.Exists(candidate))
            {
                continue;
            }

            var rules = Load(candidate);
            if (rules.Count > 0)
            {
                sourcePath = candidate;
                return rules;
            }
        }

        sourcePath = null;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> Load(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var json = File.ReadAllText(path);
            var data = JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringString);
            if (data is null)
            {
                return result;
            }

            foreach (var pair in data)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                {
                    continue;
                }

                result[pair.Key.Trim()] = pair.Value.Trim();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read legacy game profiles from {path}", ex);
        }

        return result;
    }
}
