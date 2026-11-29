using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ConsoleModeSwitcher.Services;

public sealed class HomeAssistantClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly AppSettings _settings;

    public HomeAssistantClient(AppSettings settings)
    {
        _settings = settings;
    }

    public Task<bool> TurnOnAsync(string entity) =>
        InvokeServiceAsync("media_player", "turn_on", entity, null);

    public Task<bool> TurnOffAsync(string entity) =>
        InvokeServiceAsync("media_player", "turn_off", entity, null);

    public Task<bool> SelectSourceAsync(string entity, string source) =>
        InvokeServiceAsync("media_player", "select_source", entity, new Dictionary<string, string>
        {
            ["source"] = source,
        });

    public Task<bool> PlayMediaAsync(string entity, string contentId) =>
        InvokeServiceAsync("media_player", "play_media", entity, new Dictionary<string, string>
        {
            ["media_content_type"] = "app",
            ["media_content_id"] = contentId,
        });

    public Task<bool> SendRemoteHomeAsync(string entity)
    {
        var remoteEntity = entity.StartsWith("media_player.", StringComparison.OrdinalIgnoreCase)
            ? "remote." + entity["media_player.".Length..]
            : entity;

        return InvokeServiceAsync("remote", "send_command", remoteEntity, new Dictionary<string, string>
        {
            ["command"] = "HOME",
        });
    }

    public async Task<bool> InvokeServiceAsync(
        string domain,
        string service,
        string entity,
        Dictionary<string, string>? extraData)
    {
        if (string.IsNullOrWhiteSpace(_settings.HAServer) || string.IsNullOrWhiteSpace(_settings.HAToken))
        {
            AppLogger.Warn("Home Assistant is not configured (server or token missing).");
            return false;
        }

        var body = new Dictionary<string, string>
        {
            ["entity_id"] = entity,
        };

        if (extraData is not null)
        {
            foreach (var pair in extraData)
            {
                body[pair.Key] = pair.Value;
            }
        }

        var uri = $"{_settings.HAServer.TrimEnd('/')}/api/services/{domain}/{service}";
        var json = JsonSerializer.Serialize(body, AppJsonContext.Default.DictionaryStringString);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.HAToken);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            AppLogger.Warn($"Home Assistant {domain}.{service} failed ({(int)response.StatusCode}): {text}");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Home Assistant {domain}.{service} call failed", ex);
            return false;
        }
    }
}
