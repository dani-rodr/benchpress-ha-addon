using BenchpressNotify.Benchpress;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Polling;

public static class FeedReader
{
    /// <summary>Pushes new feed items. The first call only seeds the seen set. Never marks anything read.</summary>
    public static async Task ReadAsync(PollContext ctx, PushSender send, CancellationToken ct)
    {
        var state = ctx.State;
        var seen = state.Seen.ToHashSet();
        var fresh = new List<FeedItem>();
        string? beforeId = null, beforeOccurredAt = null;
        for (var page = 0; page < 10; page++)
        {
            var result = await ctx.Api.NotificationsAsync(beforeId, beforeOccurredAt, ct);
            var items = result.Items ?? [];
            var unseen = items.Where(i => !seen.Contains(i.Id)).ToList();
            fresh.AddRange(unseen);
            if (!result.HasMore || items.Count == 0 || unseen.Count < items.Count || !state.Seeded)
            {
                break;
            }
            beforeId = items[^1].Id;
            beforeOccurredAt = items[^1].OccurredAt;
        }
        fresh = [.. fresh.OrderBy(i => i.OccurredAt ?? "", StringComparer.Ordinal)];

        if (!state.Seeded)
        {
            Log.Info($"first run: {fresh.Count} existing notifications marked seen locally, none sent");
        }
        else
        {
            var w = ctx.Wording;
            foreach (var it in fresh)
            {
                if (state.Me is not null && it.Actor?.Id == state.Me)
                {
                    continue; // our own action
                }
                if (!string.IsNullOrEmpty(it.ReadAt))
                {
                    continue; // already read on Benchpress
                }
                if (it.Kind is "launch_finished" or "run_paused")
                {
                    var rids = (it.Runs ?? []).Select(r => r.Id).ToHashSet();
                    if (it.RunId is not null)
                    {
                        rids.Add(it.RunId);
                    }
                    var known = state.SentRuns.ToHashSet();
                    known.UnionWith(state.Runs.Keys);
                    if (rids.Count > 0 && rids.IsSubsetOf(known))
                    {
                        continue; // already pushed (or will be) by the run tracker
                    }
                    var slug = Wording.Slugify(it.Task?.Title);
                    var message = it.Kind == "run_paused"
                        ? "a run paused. Needs a look."
                        : it.Runs is { Count: > 0 } runs
                            ? Wording.Summarize(runs.Select(r => (r.Kind, r.Status)).ToList())
                            : "runs done";
                    await send(new Push(w.Title(slug), message, w.RunsTag(slug)), ct);
                    state.SentRuns.AddRange(rids);
                    continue;
                }
                await send(w.DescribeFeed(it), ct);
            }
        }
        var ids = fresh.Select(i => i.Id).ToList();
        var idSet = ids.ToHashSet();
        state.Seen = RunTracker.Cap([.. state.Seen.Where(x => !idSet.Contains(x)), .. ids]);
        state.SentRuns = RunTracker.Cap(state.SentRuns);
        state.Seeded = true;
    }
}
