using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchpressNotify.Polling;
using BenchpressNotify.Shared;

namespace BenchpressNotify.HomeAssistant;

/// <summary>
/// Listens on the HA websocket for <c>mobile_app_notification_action</c> events. A tap on a countdown's Dismiss
/// button (action <c>BP_NOTIFY_DISMISS_&lt;slug&gt;</c>) clears it on the phone right away and queues the slug
/// for the poller, which keeps that task's countdown off until its runs finish.
/// </summary>
public sealed class HaEvents(Uri websocketUrl, string token, Func<string, CancellationToken, Task> onDismiss)
{
    private readonly ConcurrentQueue<string> _dismissed = new();

    /// <summary>Slugs dismissed since the last call.</summary>
    public IReadOnlyCollection<string> TakeDismissed()
    {
        var list = new List<string>();
        while (_dismissed.TryDequeue(out var slug))
        {
            list.Add(slug);
        }
        return list;
    }

    public static Uri WebsocketUrlFor(string haBaseUrl, bool inAddon)
    {
        var ws = haBaseUrl.Replace("https://", "wss://", StringComparison.Ordinal).Replace("http://", "ws://", StringComparison.Ordinal);
        // The Supervisor proxy serves it at /core/websocket; Home Assistant itself at /api/websocket.
        return new Uri(inAddon ? ws + "/websocket" : ws + "/api/websocket");
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ListenOnceAsync(ct);
                delay = TimeSpan.FromSeconds(5);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                Log.Warn($"Home Assistant websocket: {e.GetType().Name}: {e.Message}; retrying in {delay.TotalSeconds:0}s");
            }
            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 300));
        }
    }

    private async Task ListenOnceAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        await ws.ConnectAsync(websocketUrl, ct);

        using (var hello = await ReceiveAsync(ws, ct))
        {
            if (Type(hello) != "auth_required")
            {
                throw new InvalidOperationException($"unexpected first message: {Type(hello)}");
            }
        }
        await SendAsync(ws, new JsonObject { ["type"] = "auth", ["access_token"] = token }, ct);
        using (var auth = await ReceiveAsync(ws, ct))
        {
            if (Type(auth) != "auth_ok")
            {
                throw new InvalidOperationException($"websocket auth failed: {Type(auth)}");
            }
        }
        await SendAsync(ws, new JsonObject
        {
            ["id"] = 1,
            ["type"] = "subscribe_events",
            ["event_type"] = "mobile_app_notification_action",
        }, ct);
        Log.Debug("listening for notification actions on the Home Assistant websocket");

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var msg = await ReceiveAsync(ws, ct);
            if (ActionOf(msg.RootElement) is { } action && action.StartsWith(Countdown.DismissPrefix, StringComparison.Ordinal))
            {
                var slug = action[Countdown.DismissPrefix.Length..];
                if (slug.Length > 0)
                {
                    _dismissed.Enqueue(slug);
                    try
                    {
                        await onDismiss(slug, ct);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        Log.Warn($"could not clear the dismissed countdown: {e.GetType().Name}");
                    }
                }
            }
        }
    }

    internal static string? ActionOf(JsonElement msg)
    {
        if (msg.ValueKind == JsonValueKind.Object
            && msg.TryGetProperty("type", out var type) && type.ValueEquals("event")
            && msg.TryGetProperty("event", out var ev) && ev.ValueKind == JsonValueKind.Object
            && ev.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String)
        {
            return action.GetString();
        }
        return null;
    }

    private static string? Type(JsonDocument doc) =>
        doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;

    private static Task SendAsync(ClientWebSocket ws, JsonObject message, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, ct);

    private static async Task<JsonDocument> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>();
        while (true)
        {
            var memory = buffer.GetMemory(8192);
            var result = await ws.ReceiveAsync(memory, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("closed by Home Assistant");
            }
            buffer.Advance(result.Count);
            if (result.EndOfMessage)
            {
                return JsonDocument.Parse(buffer.WrittenMemory);
            }
        }
    }
}
