using BenchpressNotify.Benchpress;
using BenchpressNotify.Config;
using BenchpressNotify.Polling;
using Microsoft.Extensions.Time.Testing;

namespace BenchpressNotify.Tests;

internal sealed class FakeApi : IBenchpressApi
{
    public Queue<Func<string?, MonitorDelta>> Monitor { get; } = new();
    public Dictionary<string, RunStatus> RunStatuses { get; } = [];
    public List<NotificationsPage> Pages { get; } = [];
    public Dictionary<string, RunDetail> RunDetails { get; } = [];
    public List<string?> MonitorCursorsSeen { get; } = [];

    public Task<MonitorDelta> MonitorDeltaAsync(string projectId, string? cursor, CancellationToken ct)
    {
        MonitorCursorsSeen.Add(cursor);
        return Task.FromResult(Monitor.Count > 0 ? Monitor.Dequeue()(cursor) : new MonitorDelta([], cursor, false));
    }

    public Task<RunsStatusResponse> RunsStatusAsync(IReadOnlyList<string> runIds, CancellationToken ct) =>
        Task.FromResult(new RunsStatusResponse([.. runIds.Where(RunStatuses.ContainsKey).Select(id => RunStatuses[id])]));

    public Task<NotificationsPage> NotificationsAsync(string? beforeId, string? beforeOccurredAt, CancellationToken ct)
    {
        if (beforeId is null)
        {
            return Task.FromResult(Pages.FirstOrDefault() ?? new NotificationsPage([], false));
        }
        var idx = Pages.FindIndex(p => p.Items?.LastOrDefault()?.Id == beforeId);
        return Task.FromResult(idx >= 0 && idx + 1 < Pages.Count ? Pages[idx + 1] : new NotificationsPage([], false));
    }

    public Task<RunDetail> RunAsync(string runId, CancellationToken ct) =>
        Task.FromResult(RunDetails.GetValueOrDefault(runId) ?? new RunDetail(null));

    public Task<Navigation> NavigationAsync(CancellationToken ct) => Task.FromResult(new Navigation(new UnreadNotifications(0)));
}

internal sealed class Harness
{
    public FakeApi Api { get; } = new();
    public PollState State { get; } = new();
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.Parse("2026-12-07T10:00:00Z"));
    public List<Push> Sent { get; } = [];
    public AddonOptions Options { get; init; } = new();

    public Harness() => Clock.SetLocalTimeZone(TimeZoneInfo.Utc);

    public PollContext Ctx => new(Api, State, Options, Clock);

    public Task Send(Push p, CancellationToken ct)
    {
        Sent.Add(p);
        return Task.CompletedTask;
    }

    public void TrackRun(string id, string task, string status = "queued", string? kind = "model", string? queuedAt = "q1") =>
        State.Runs[id] = new TrackedRun { Task = task, Status = status, Kind = kind, QueuedAt = queuedAt };
}
