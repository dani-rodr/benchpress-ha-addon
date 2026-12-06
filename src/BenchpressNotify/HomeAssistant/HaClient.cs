using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using BenchpressNotify.Benchpress;
using BenchpressNotify.Config;
using BenchpressNotify.Polling;
using BenchpressNotify.Shared;

namespace BenchpressNotify.HomeAssistant;

/// <summary>Home Assistant REST: through the Supervisor proxy in the add-on, or HA_URL + HA_TOKEN locally.</summary>
public sealed class HaClient(HttpClient http, string baseUrl, string token)
{
    public const string AuthNotificationId = "benchpress_notify_auth";

    public async Task CallServiceAsync(string domain, string service, JsonObject data, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/services/{domain}/{service}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = new StringContent(data.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Home Assistant {domain}.{service} failed: HTTP {(int)resp.StatusCode}");
        }
    }

    public async Task<int> PingAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(req, ct);
        return (int)resp.StatusCode;
    }

    /// <summary>Shows (message) or dismisses (null) the HA persistent notification about the Benchpress sign-in.</summary>
    public Task AuthNotificationAsync(string? message, CancellationToken ct) => message is null
        ? CallServiceAsync("persistent_notification", "dismiss", new JsonObject { ["notification_id"] = AuthNotificationId }, ct)
        : CallServiceAsync("persistent_notification", "create", new JsonObject
        {
            ["notification_id"] = AuthNotificationId,
            ["title"] = "Benchpress Notify: sign-in needed",
            ["message"] = "The Benchpress sign-in stopped working. On the PC run `mise run auth` in the add-on repo, "
                          + "paste the client id and refresh token into the add-on options, and restart the add-on.",
        }, ct);
}

/// <summary>Turns a <see cref="Push"/> into a notify.* call (same payload as bp-notify.py's ha_push).</summary>
public sealed class HaNotifier(HaClient ha, AddonOptions options)
{
    public static JsonObject Payload(Push push, AddonOptions options)
    {
        if (push.IsClear)
        {
            return new JsonObject { ["message"] = Push.ClearMessage, ["data"] = new JsonObject { ["tag"] = push.Tag } };
        }
        var data = new JsonObject
        {
            ["tag"] = push.Tag,
            ["group"] = options.NotificationGroup,
            ["priority"] = "high",
            ["ttl"] = 0,
            ["clickAction"] = options.ClickAction,
            ["icon_url"] = BenchpressConstants.IconUrl,
            ["notification_icon"] = BenchpressConstants.StatusIcon,
        };
        foreach (var (key, value) in push.Extra ?? [])
        {
            data[key] = value?.DeepClone();
        }
        return new JsonObject { ["title"] = push.Title, ["message"] = push.Message, ["data"] = data };
    }

    public async Task SendAsync(Push push, CancellationToken ct)
    {
        await ha.CallServiceAsync("notify", options.NotifyService, Payload(push, options), ct);
        Log.Info($"sent [{push.Tag}] {push.Title} | {push.Message}");
    }

    public static Task PrintAsync(Push push, CancellationToken ct)
    {
        Log.Info($"WOULD SEND [{push.Tag}] {push.Title} | {push.Message}" + (push.Extra is null ? "" : $" | {push.Extra.ToJsonString()}"));
        return Task.CompletedTask;
    }
}
