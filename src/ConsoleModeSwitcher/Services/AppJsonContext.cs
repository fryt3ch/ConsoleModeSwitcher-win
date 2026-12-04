using System.Text.Json;
using System.Text.Json.Serialization;

namespace ConsoleModeSwitcher.Services;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(DisplayProfileFile))]
[JsonSerializable(typeof(MonitorProfileFile))]
[JsonSerializable(typeof(MonitorConfigFile))]
[JsonSerializable(typeof(LegacyMonitorProfileFile))]
[JsonSerializable(typeof(AudioEndpointRef))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class AppJsonContext : JsonSerializerContext
{
}
