using System.Text.Json.Nodes;
using BenchpressNotify.Benchpress;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Polling;

/// <summary>
/// Live countdown for every task with runs queued or running: queue position and start ETA, then running/done
/// counts, as a pinned Android live update with Benchpress and Dismiss buttons. It ends with the "runs done" push
/// (RunTracker), when its runs leave the tracker, after 24 h, or when Dismiss is tapped (until that task's runs finish).
/// </summary>
public static class Countdown
{
    public const string DismissPrefix = "BP_NOTIFY_DISMISS_";
    private const long MaxAge = 24 * 3600;

    public static async Task UpdateAsync(PollContext ctx, IReadOnlyCollection<string> dismissedNow, PushSender send, CancellationToken ct)
    {
        var state = ctx.State;
        var w = ctx.Wording;
        if (!ctx.Options.LiveCountdown)
        {
            state.Eta.Clear();
            state.Dismissed.Clear();
            return;
        }
        foreach (var slug in dismissedNow)
        {
            Log.Info($"countdown dismissed on the phone: {slug}");
            state.Dismissed[slug] = ctx.Now;
            state.Eta.Remove(slug);
        }

        var bySlug = new Dictionary<string, string>();
        foreach (var (taskId, slug) in state.Titles)
        {
            bySlug[slug] = taskId;
        }
        var activeTasks = state.Runs.Values.Select(r => r.Task).ToHashSet();
        foreach (var slug in state.Dismissed.Keys.ToList())
        {
            if (!(bySlug.TryGetValue(slug, out var t) && activeTasks.Contains(t)))
            {
                state.Dismissed.Remove(slug); // its runs finished: the next launch gets a countdown again
            }
        }

        var candidates = activeTasks.Select(state.SlugFor)
            .Where(s => s != "task" && !state.Dismissed.ContainsKey(s))
            .Concat(state.Eta.Keys)
            .Distinct()
            .ToList();
        foreach (var slug in candidates)
        {
            var taskId = bySlug.GetValueOrDefault(slug);
            var note = taskId is null ? null : await NotificationAsync(ctx, slug, taskId, ct);
            state.Eta.TryGetValue(slug, out var eta);
            var expired = eta is not null && ctx.Now - eta.Added > MaxAge;
            if (expired || (eta?.Last is not null && note is null))
            {
                // Its runs left the tracker without a "done" (deleted, no longer visible), or it ran for a day:
                // take it off the phone too, or it stays pinned.
                await send(new Push(w.Title(slug), Push.ClearMessage, w.RunsTag(slug)), ct);
                state.Eta.Remove(slug);
                if (expired)
                {
                    state.Dismissed[slug] = ctx.Now;
                }
                Log.Info($"countdown ended for {slug}: {(expired ? "24 h limit" : "its runs are no longer tracked")}");
                continue;
            }
            if (note is null || eta is null)
            {
                continue;
            }
            var key = $"{note.Title}\n{note.Message}\n{note.Extra?["when"]?.ToJsonString()}";
            if (eta.Last != key)
            {
                await send(note, ct);
                eta.Last = key;
            }
        }
    }

    /// <summary>The countdown push for a task, or null while its runs aren't visible yet.</summary>
    internal static async Task<Push?> NotificationAsync(PollContext ctx, string slug, string taskId, CancellationToken ct)
    {
        var state = ctx.State;
        var w = ctx.Wording;
        var mine = state.Runs.Where(kv => kv.Value.Task == taskId).ToList();
        if (mine.Count == 0)
        {
            return null;
        }
        if (!state.Eta.TryGetValue(slug, out var eta))
        {
            eta = state.Eta[slug] = new EtaState { Added = ctx.Now };
        }
        var total = mine.Count;
        var queued = mine.Where(kv => kv.Value.Status is "queued" or "claimed").ToList();
        var settled = mine.Count(kv => BenchpressConstants.TerminalStatuses.Contains(kv.Value.Status ?? ""));
        var running = total - queued.Count - settled;
        var tag = w.RunsTag(slug);

        if (queued.Count > 0 && running == 0 && settled == 0)
        {
            var q = (await ctx.Api.RunAsync(queued[0].Key, ct)).Queue;
            var start = q?.ExpectedStart?.From;
            var held = q?.HeldUntil ?? q?.NotBefore;
            if (start is not null)
            {
                eta.Start = PollContext.IsoTs(start); // remembered for the short holds, which come without an estimate
            }
            if (q?.Ahead is null || eta.Start is null)
            {
                var note = held is null ? "" : $", queue paused until {ctx.HhMm(PollContext.IsoTs(held))}";
                return new Push(w.StateTitle(slug, "queued"), $"{total} runs queued, no ETA yet{note}", tag,
                    Extras(ctx, slug, taskId, chronometer: false));
            }
            var startTs = eta.Start.Value;
            var late = startTs <= ctx.Now;
            var when = late ? $"Was due ~{ctx.HhMm(startTs)}, starting any minute" : $"Starts ~{ctx.HhMm(startTs)}";
            if (start is null && held is not null)
            {
                when += $" (queue paused until {ctx.HhMm(PollContext.IsoTs(held))})"; // keep the last estimate
            }
            return new Push(w.QueuedTitle(q.Position, slug), $"{total} runs queued, {q.Ahead} ahead. {when}", tag,
                Extras(ctx, slug, taskId, chronometer: !late, when: startTs));
        }

        var starts = mine.Where(kv => kv.Value.StartedAt is not null).Select(kv => PollContext.IsoTs(kv.Value.StartedAt!)).ToList();
        var began = starts.Count > 0 ? starts.Min() : ctx.Now;
        var parts = new List<string> { $"{running} running", $"{settled}/{total} done" };
        if (queued.Count > 0)
        {
            parts.Add($"{queued.Count} queued");
        }
        return new Push(w.StateTitle(slug, "running"), string.Join(", ", parts) + $". Started {ctx.HhMm(began)}", tag,
            Extras(ctx, slug, taskId, chronometer: true, when: began));
    }

    /// <summary>The pinned look: an Android live update with Benchpress and Dismiss buttons; updates are silent.</summary>
    internal static JsonObject Extras(PollContext ctx, string slug, string taskId, bool chronometer, long? when = null)
    {
        var extra = new JsonObject
        {
            ["live_update"] = true,
            ["sticky"] = "true",
            ["alert_once"] = true,
            // The pill by the camera: bench icon only. A zero-width label keeps the title off it.
            ["critical_text"] = "​",
            ["notification_icon"] = BenchpressConstants.StatusIcon,
            ["chronometer"] = chronometer,
            ["actions"] = new JsonArray(
                new JsonObject { ["action"] = "URI", ["title"] = "Benchpress", ["uri"] = $"{BenchpressConstants.Base}/tasks/{taskId}" },
                new JsonObject { ["action"] = DismissPrefix + slug, ["title"] = "Dismiss" }),
        };
        if (when is not null)
        {
            extra["when"] = when.Value;
        }
        return extra;
    }
}
