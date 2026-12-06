using System.Text.Json;
using System.Text.Json.Serialization;

namespace BenchpressNotify.Benchpress;

// Shapes of the Benchpress REST API (/api/v1) as read by scripts/bp-notify.py. Only the fields used are mapped.

public sealed record MonitorDelta(List<MonitorItem>? Items, string? Cursor, bool HasMore);

/// <summary>kind "task": TaskId, Title, AssigneeId. kind "run": Id, TaskId, RunKind, Status, QueuedAt.</summary>
public sealed record MonitorItem(
    string Kind,
    string? Id = null,
    string? TaskId = null,
    string? Title = null,
    string? AssigneeId = null,
    string? RunKind = null,
    string? Status = null,
    string? QueuedAt = null);

public sealed record RunsStatusRequest(List<string> Runs);

public sealed record RunsStatusResponse(List<RunStatus>? Runs);

public sealed record RunStatus(string Id, string Status, string? Kind = null, string? LaunchGroupId = null, string? StartedAt = null);

public sealed record NotificationsPage(List<FeedItem>? Items, bool HasMore);

public sealed record FeedItem(
    string Id,
    string? Kind = null,
    string? OccurredAt = null,
    string? ReadAt = null,
    FeedActor? Actor = null,
    FeedTask? Task = null,
    string? Area = null,
    FeedDetails? Details = null,
    List<FeedRun>? Runs = null,
    string? RunId = null);

public sealed record FeedActor(string? Id);

public sealed record FeedTask(string? Title);

public sealed record FeedDetails(JsonElement? Decision)
{
    public string DecisionText => Decision is { ValueKind: JsonValueKind.String } d ? d.GetString() ?? "" : "";
}

public sealed record FeedRun(string Id, string? Kind = null, string? Status = null);

public sealed record RunDetail(RunQueue? Queue);

public sealed record RunQueue(int? Position, int? Ahead, ExpectedStart? ExpectedStart, string? HeldUntil, string? NotBefore);

public sealed record ExpectedStart(string? From, string? To);

public sealed record Navigation(UnreadNotifications? UnreadNotifications);

public sealed record UnreadNotifications(int? All);

public sealed record ApiErrorBody(ApiErrorDetail? Error);

public sealed record ApiErrorDetail(string? Code);

// OAuth (Benchpress's own MCP authorization server).

public sealed record ClientRegistration(
    [property: JsonPropertyName("client_name")] string ClientName,
    [property: JsonPropertyName("redirect_uris")] List<string> RedirectUris,
    [property: JsonPropertyName("grant_types")] List<string> GrantTypes,
    [property: JsonPropertyName("response_types")] List<string> ResponseTypes,
    [property: JsonPropertyName("token_endpoint_auth_method")] string TokenEndpointAuthMethod,
    [property: JsonPropertyName("scope")] string Scope);

public sealed record ClientRegistrationResponse([property: JsonPropertyName("client_id")] string? ClientId);

public sealed record TokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("error_description")] string? ErrorDescription);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MonitorDelta))]
[JsonSerializable(typeof(RunsStatusRequest))]
[JsonSerializable(typeof(RunsStatusResponse))]
[JsonSerializable(typeof(NotificationsPage))]
[JsonSerializable(typeof(RunDetail))]
[JsonSerializable(typeof(Navigation))]
[JsonSerializable(typeof(ApiErrorBody))]
[JsonSerializable(typeof(ClientRegistration))]
[JsonSerializable(typeof(ClientRegistrationResponse))]
[JsonSerializable(typeof(TokenResponse))]
internal sealed partial class BenchpressJsonContext : JsonSerializerContext;
