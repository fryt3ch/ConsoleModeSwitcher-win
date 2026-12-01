using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ConsoleModeSwitcher.Services;

public sealed record SteamGame(ulong AppId, string Name, string Source)
{
    public string RuleKey => $"appid:{AppId}";
    public string DisplayName => string.IsNullOrWhiteSpace(Name)
        ? $"appid:{AppId} [{Source}]"
        : $"{Name} ({AppId}) [{Source}]";
}

public static class SteamGameScanner
{
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, (DateTime MtimeUtc, SteamGame Game)> ManifestCache = new(StringComparer.OrdinalIgnoreCase);

    private static string? _librariesRoot;
    private static DateTime _librariesFileMtime;
    private static List<string>? _librariesCache;

    public static string? GetSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") as string;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read Steam path from registry", ex);
            return null;
        }
    }

    public static IReadOnlyList<SteamGame> Scan(string? steamPath = null)
    {
        steamPath ??= GetSteamPath();
        if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
        {
            AppLogger.Warn("Steam installation not found.");
            return Array.Empty<SteamGame>();
        }

        var map = new Dictionary<ulong, SteamGame>();
        foreach (var game in GetInstalledApps(steamPath))
        {
            map.TryAdd(game.AppId, game);
        }

        foreach (var game in GetShortcutApps(steamPath))
        {
            map.TryAdd(game.AppId, game);
        }

        return map.Values
            .OrderBy(game => game.Source, StringComparer.Ordinal)
            .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static IReadOnlyList<SteamGame> ScanCached(string? steamPath = null)
    {
        steamPath ??= GetSteamPath();
        if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
        {
            return Array.Empty<SteamGame>();
        }

        var map = new Dictionary<ulong, SteamGame>();

        lock (CacheLock)
        {
            foreach (var game in GetInstalledAppsCached(steamPath))
            {
                map.TryAdd(game.AppId, game);
            }
        }

        foreach (var game in GetShortcutApps(steamPath))
        {
            map.TryAdd(game.AppId, game);
        }

        return map.Values
            .OrderBy(game => game.Source, StringComparer.Ordinal)
            .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static ulong GetRunningAppId()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var raw = key?.GetValue("RunningAppID");
            return raw switch
            {
                int value => unchecked((uint)value),
                uint value => value,
                long value => unchecked((uint)value),
                ulong value => unchecked((uint)value),
                _ => 0,
            };
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read Steam RunningAppID", ex);
            return 0;
        }
    }

    private static IEnumerable<SteamGame> GetInstalledAppsCached(string root)
    {
        var result = new List<SteamGame>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var library in GetLibraries(root))
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps))
            {
                continue;
            }

            foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                seen.Add(manifest);

                try
                {
                    var mtime = File.GetLastWriteTimeUtc(manifest);
                    if (ManifestCache.TryGetValue(manifest, out var cached) && cached.MtimeUtc == mtime)
                    {
                        result.Add(cached.Game);
                        continue;
                    }

                    var text = File.ReadAllText(manifest);
                    var idMatch = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"");
                    if (!idMatch.Success || !ulong.TryParse(idMatch.Groups[1].Value, out var appId))
                    {
                        continue;
                    }

                    var nameMatch = Regex.Match(text, "\"name\"\\s+\"([^\"]*)\"");
                    var name = nameMatch.Success ? nameMatch.Groups[1].Value : string.Empty;
                    var game = new SteamGame(appId, name, "Steam");

                    ManifestCache[manifest] = (mtime, game);
                    result.Add(game);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Failed to parse appmanifest {manifest}", ex);
                }
            }
        }

        foreach (var stale in ManifestCache.Keys.Where(path => !seen.Contains(path)).ToArray())
        {
            ManifestCache.Remove(stale);
        }

        return result;
    }

    private static IReadOnlyList<string> GetLibraries(string root)
    {
        var libraryFile = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        var mtime = File.Exists(libraryFile) ? File.GetLastWriteTimeUtc(libraryFile) : DateTime.MinValue;

        if (_librariesCache is not null &&
            string.Equals(_librariesRoot, root, StringComparison.OrdinalIgnoreCase) &&
            _librariesFileMtime == mtime)
        {
            return _librariesCache;
        }

        var libraries = new List<string> { root };

        try
        {
            if (File.Exists(libraryFile))
            {
                var content = File.ReadAllText(libraryFile);
                foreach (Match match in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                {
                    libraries.Add(match.Groups[1].Value.Replace("\\\\", "\\"));
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read libraryfolders.vdf at {libraryFile}", ex);
        }

        _librariesRoot = root;
        _librariesFileMtime = mtime;
        _librariesCache = libraries.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return _librariesCache;
    }

    private static IEnumerable<SteamGame> GetInstalledApps(string root)
    {
        var result = new List<SteamGame>();
        var libraries = new List<string> { root };
        var libraryFile = Path.Combine(root, "steamapps", "libraryfolders.vdf");

        try
        {
            if (File.Exists(libraryFile))
            {
                var content = File.ReadAllText(libraryFile);
                foreach (Match match in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                {
                    libraries.Add(match.Groups[1].Value.Replace("\\\\", "\\"));
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to read libraryfolders.vdf at {libraryFile}", ex);
        }

        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps))
            {
                continue;
            }

            foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                try
                {
                    var text = File.ReadAllText(manifest);
                    var idMatch = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"");
                    if (!idMatch.Success || !ulong.TryParse(idMatch.Groups[1].Value, out var appId))
                    {
                        continue;
                    }

                    var nameMatch = Regex.Match(text, "\"name\"\\s+\"([^\"]*)\"");
                    var name = nameMatch.Success ? nameMatch.Groups[1].Value : string.Empty;
                    result.Add(new SteamGame(appId, name, "Steam"));
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Failed to parse appmanifest {manifest}", ex);
                }
            }
        }

        return result;
    }

    private static IEnumerable<SteamGame> GetShortcutApps(string root)
    {
        var result = new List<SteamGame>();
        var files = new List<string>();

        int activeUser = 0;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            if (key?.GetValue("ActiveUser") is { } raw)
            {
                activeUser = Convert.ToInt32(raw);
            }
        }
        catch
        {
            // ignore
        }

        if (activeUser > 0)
        {
            files.Add(Path.Combine(root, "userdata", activeUser.ToString(), "config", "shortcuts.vdf"));
        }
        else
        {
            var userData = Path.Combine(root, "userdata");
            if (Directory.Exists(userData))
            {
                foreach (var directory in Directory.EnumerateDirectories(userData))
                {
                    files.Add(Path.Combine(directory, "config", "shortcuts.vdf"));
                }
            }
        }

        foreach (var file in files.Where(File.Exists))
        {
            try
            {
                var data = ReadShortcutVdf(file);
                foreach (var value in data.Values)
                {
                    if (value is not Dictionary<string, object?> shortcut)
                    {
                        continue;
                    }

                    if (!shortcut.TryGetValue("appid", out var rawAppId) || rawAppId is null)
                    {
                        continue;
                    }

                    var appId = ToAppId(rawAppId);
                    if (appId == 0)
                    {
                        continue;
                    }

                    var name = shortcut.TryGetValue("AppName", out var rawName)
                        ? rawName?.ToString() ?? string.Empty
                        : string.Empty;

                    result.Add(new SteamGame(appId, name, "Shortcut"));
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Failed to parse shortcuts {file}", ex);
            }
        }

        return result;
    }

    private static uint ToAppId(object raw) => raw switch
    {
        int value => unchecked((uint)value),
        uint value => value,
        long value => unchecked((uint)value),
        ulong value => unchecked((uint)value),
        _ => uint.TryParse(raw.ToString(), out var parsed) ? parsed : 0,
    };

    private static Dictionary<string, object?> ReadShortcutVdf(string path)
    {
        var reader = new VdfBinaryReader(File.ReadAllBytes(path));
        reader.Position = 1;
        _ = reader.ReadCString();
        return reader.ReadNode();
    }

    private sealed class VdfBinaryReader
    {
        private readonly byte[] _bytes;
        private int _position;

        public VdfBinaryReader(byte[] bytes)
        {
            _bytes = bytes;
        }

        public int Position
        {
            get => _position;
            set => _position = value;
        }

        public string ReadCString()
        {
            var builder = new StringBuilder();
            while (_position < _bytes.Length)
            {
                var value = _bytes[_position++];
                if (value == 0)
                {
                    break;
                }

                builder.Append((char)value);
            }

            return builder.ToString();
        }

        public Dictionary<string, object?> ReadNode()
        {
            var node = new Dictionary<string, object?>(StringComparer.Ordinal);

            while (_position < _bytes.Length)
            {
                var type = _bytes[_position++];
                if (type == 0x08)
                {
                    break;
                }

                var key = ReadCString();
                node[key] = type switch
                {
                    0x00 => ReadNode(),
                    0x01 => ReadCString(),
                    0x02 => ReadInt32(),
                    0x03 => ReadSingle(),
                    0x07 => ReadUInt64(),
                    0x0A => ReadInt64(),
                    _ => null,
                };
            }

            return node;
        }

        private void Ensure(int count)
        {
            if (_position + count > _bytes.Length)
            {
                throw new EndOfStreamException("Unexpected end of VDF data.");
            }
        }

        private int ReadInt32()
        {
            Ensure(4);
            var value = BitConverter.ToInt32(_bytes, _position);
            _position += 4;
            return value;
        }

        private float ReadSingle()
        {
            Ensure(4);
            var value = BitConverter.ToSingle(_bytes, _position);
            _position += 4;
            return value;
        }

        private ulong ReadUInt64()
        {
            Ensure(8);
            var value = BitConverter.ToUInt64(_bytes, _position);
            _position += 8;
            return value;
        }

        private long ReadInt64()
        {
            Ensure(8);
            var value = BitConverter.ToInt64(_bytes, _position);
            _position += 8;
            return value;
        }
    }
}
