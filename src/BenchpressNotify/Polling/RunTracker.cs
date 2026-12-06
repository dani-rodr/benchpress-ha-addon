using BenchpressNotify.Benchpress;

namespace BenchpressNotify.Polling;

public static class RunTracker
{
    /// <summary>Pushes when every run of a launch has settled, or when a run pauses.</summary>
    public static async Task CheckAsync(PollContext ctx, PushSender send, CancellationToken ct)
    {
        var state = ctx.State;
        var runs = state.Runs;
        if (runs.Count == 0)
        {
            return;
        }
        var ids = runs.Keys.ToList();
        var got = new Dictionary<string, RunStatus>();
        foreach (var chunk in ids.Chunk(50))
        {
            foreach (var r in (await ctx.Api.RunsStatusAsync(chunk, ct)).Runs ?? [])
            {
                got[r.Id] = r;
            }
        }
        foreach (var (rid, r) in got)
        {
            if (runs.TryGetValue(rid, out var tracked))
            {
                tracked.Status = r.Status;
                tracked.Kind = r.Kind ?? tracked.Kind;
                tracked.Group = r.LaunchGroupId;
                tracked.StartedAt = r.StartedAt;
            }
        }
        foreach (var rid in ids.Where(rid => !got.ContainsKey(rid)))
        {
            // Gone (deleted or no longer visible): stop tracking it after a few misses.
            if (++runs[rid].Missing >= 3)
            {
                runs.Remove(rid);
            }
        }

        var w = ctx.Wording;
        foreach (var r in runs.Values.Where(r => r.Status == "paused" && !r.PausedSent))
        {
            var slug = state.SlugFor(r.Task);
            if (state.Eta.ContainsKey(slug))
            {
                await send(new Push(w.Title(slug), Push.ClearMessage, w.RunsTag(slug)), ct); // so it alerts
            }
            await send(new Push(w.Title(slug), "a run paused. Needs a look.", w.RunsTag(slug)), ct);
            r.PausedSent = true;
        }

        var groups = runs.Where(kv => got.ContainsKey(kv.Key))
            .GroupBy(kv => kv.Value.Group ?? $"{kv.Value.Task}|{kv.Value.QueuedAt}", kv => kv.Key)
            .Select(g => g.ToList())
            .ToList();
        foreach (var members in groups)
        {
            if (!members.All(m => BenchpressConstants.TerminalStatuses.Contains(runs[m].Status ?? "")))
            {
                continue;
            }
            var slug = state.SlugFor(runs[members[0]].Task);
            if (state.Eta.Remove(slug))
            {
                // The countdown shares this tag and alerts only once; clear it so "done" makes a sound.
                await send(new Push(w.Title(slug), Push.ClearMessage, w.RunsTag(slug)), ct);
            }
            var summary = Wording.Summarize(members.Select(m => (runs[m].Kind, runs[m].Status)).ToList());
            await send(new Push(w.Title(slug), summary, w.RunsTag(slug)), ct);
            state.SentRuns.AddRange(members);
            foreach (var m in members)
            {
                runs.Remove(m);
            }
        }
        state.SentRuns = Cap(state.SentRuns);
    }

    internal static List<string> Cap(List<string> list) =>
        list.Count > PollState.SeenCap ? list[^PollState.SeenCap..] : list;
}
