using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using static BenchpressNotify.Benchpress.BenchpressConstants;

namespace BenchpressNotify.Benchpress;

/// <summary>The read-only Benchpress operations the poller uses.</summary>
public interface IBenchpressApi
{
    Task<MonitorDelta> MonitorDeltaAsync(string projectId, string? cursor, CancellationToken ct);
    Task<RunsStatusResponse> RunsStatusAsync(IReadOnlyList<string> runIds, CancellationToken ct);
    Task<NotificationsPage> NotificationsAsync(string? beforeId, string? beforeOccurredAt, CancellationToken ct);
    Task<RunDetail> RunAsync(string runId, CancellationToken ct);
    Task<Navigation> NavigationAsync(CancellationToken ct);
}

/// <summary>Benchpress REST (/api/v1), read scope only. On 401 it refreshes the token once and retries.</summary>
public sealed class BenchpressApi(HttpClient http, AccessTokens tokens) : IBenchpressApi
{
    private static BenchpressJsonContext Json => BenchpressJsonContext.Default;

    public Task<MonitorDelta> MonitorDeltaAsync(string projectId, string? cursor, CancellationToken ct) =>
        GetAsync($"/projects/{Uri.EscapeDataString(projectId)}/monitor/delta", [("limit", "200"), ("cursor", cursor)], Json.MonitorDelta, ct);

    public Task<RunsStatusResponse> RunsStatusAsync(IReadOnlyList<string> runIds, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/runs/status", JsonContent.Create(new RunsStatusRequest([.. runIds]), Json.RunsStatusRequest), Json.RunsStatusResponse, ct);

    public Task<NotificationsPage> NotificationsAsync(string? beforeId, string? beforeOccurredAt, CancellationToken ct) =>
        GetAsync("/notifications", [("limit", "50"), ("beforeId", beforeId), ("beforeOccurredAt", beforeOccurredAt)], Json.NotificationsPage, ct);

    public Task<RunDetail> RunAsync(string runId, CancellationToken ct) =>
        GetAsync($"/runs/{Uri.EscapeDataString(runId)}", [], Json.RunDetail, ct);

    public Task<Navigation> NavigationAsync(CancellationToken ct) =>
        GetAsync("/session/navigation", [], Json.Navigation, ct);

    private Task<T> GetAsync<T>(string path, (string Key, string? Value)[] query, JsonTypeInfo<T> type, CancellationToken ct)
    {
        var pairs = query.Where(q => q.Value is not null).Select(q => KeyValuePair.Create(q.Key, q.Value!)).ToList();
        var url = pairs.Count == 0 ? path : path + "?" + OAuthClient.Query(pairs);
        return SendAsync(HttpMethod.Get, url, null, type, ct);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> type, CancellationToken ct)
    {
        var body = content is null ? null : await content.ReadAsByteArrayAsync(ct);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, Api + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(ct));
            if (body is not null)
            {
                req.Content = new ByteArrayContent(body);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            using var resp = await http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (attempt == 0)
                {
                    await tokens.RefreshAsync(ct);
                    continue;
                }
                throw new AuthException("Benchpress refused the fresh token (HTTP 401); paste a new sign-in into the add-on options");
            }
            if (!resp.IsSuccessStatusCode)
            {
                throw await ErrorAsync(resp, ct);
            }
            return await resp.Content.ReadFromJsonAsync(type, ct)
                ?? throw new ApiException((int)resp.StatusCode, "empty body");
        }
    }

    private static async Task<ApiException> ErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        string? code = null;
        try
        {
            code = (await resp.Content.ReadFromJsonAsync(Json.ApiErrorBody, ct))?.Error?.Code;
        }
        catch (JsonException)
        {
        }
        catch (NotSupportedException)
        {
        }
        TimeSpan? retryAfter = null;
        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            code ??= "RATE_LIMITED";
            retryAfter = resp.Headers.RetryAfter?.Delta
                ?? (resp.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        }
        return new ApiException((int)resp.StatusCode, code, retryAfter);
    }

    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return http;
    }
}
