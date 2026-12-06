using BenchpressNotify.Benchpress;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Polling;

public static class MonitorReader
{
    /// <summary>Advances our monitor cursor; records task slugs, our user id and the active runs.</summary>
    public static async Task ReadAsync(PollContext ctx, CancellationToken ct)
    {
        var state = ctx.State;
        var cursor = state.MonitorCursor;
        var items = new List<MonitorItem>();
        for (var page = 0; page < 20; page++)
        {
            MonitorDelta delta;
            try
            {
                delta = await ctx.Api.MonitorDeltaAsync(ctx.Options.ProjectId, cursor, ct);
            }
            catch (ApiException e) when (e.Status == 400 && cursor is not null)
            {
                Log.Info("monitor cursor refused; taking a new snapshot");
                cursor = null;
                items.Clear();
                continue;
            }
            items.AddRange(delta.Items ?? []);
            cursor = delta.Cursor ?? cursor;
            if (!delta.HasMore)
            {
                break;
            }
        }
        state.MonitorCursor = cursor;
        foreach (var it in items)
        {
            if (it.Kind == "task" && it.TaskId is not null)
            {
                state.Titles[it.TaskId] = Wording.Slugify(it.Title);
                if (!string.IsNullOrEmpty(it.AssigneeId))
                {
                    state.Me = it.AssigneeId; // the monitor shows only our own tasks
                }
            }
            else if (it.Kind == "run" && it.Id is not null && it.TaskId is not null
                     && !BenchpressConstants.TerminalStatuses.Contains(it.Status ?? "")
                     && !state.Runs.ContainsKey(it.Id))
            {
                state.Runs[it.Id] = new TrackedRun { Task = it.TaskId, Kind = it.RunKind, Status = it.Status, QueuedAt = it.QueuedAt };
            }
        }
    }
}
