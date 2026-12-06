using BenchpressNotify.Benchpress;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Polling;

/// <summary>One poll, and the long-running loop around it (backoff, alerts, state saving).</summary>
public sealed class Poller(PollContext ctx, string statePath, PushSender send, Func<IReadOnlyCollection<string>> takeDismissed)
{
    /// <summary>A gap this long since the last good poll folds the backlog into one catch-up push.</summary>
    public const long AwayAfter = 2 * 3600;

    /// <summary>Called when polling fails for auth reasons, and again (with null) once it works again.</summary>
    public Func<string?, CancellationToken, Task>? OnAuthProblem { get; init; }

    public static async Task PollOnceAsync(PollContext ctx, IReadOnlyCollection<string> dismissed, PushSender send, CancellationToken ct)
    {
        var state = ctx.State;
        var prev = state.LastOkTs;
        var away = state.Seeded && prev is not null && ctx.Now - prev.Value > AwayAfter;
        var held = new List<Push>();
        PushSender hold = (p, c) =>
        {
            if (p.IsClear)
            {
                return send(p, c);
            }
            held.Add(p);
            return Task.CompletedTask;
        };

        await MonitorReader.ReadAsync(ctx, ct);
        await RunTracker.CheckAsync(ctx, away ? hold : send, ct);
        await Countdown.UpdateAsync(ctx, dismissed, send, ct);
        await FeedReader.ReadAsync(ctx, away ? hold : send, ct);
        if (held.Count > 0)
        {
            var hours = (long)Math.Round((ctx.Now - prev!.Value) / 3600.0);
            Log.Info($"back after ~{hours}h: {held.Count} updates folded into one push");
            var prefix = ctx.Options.TitlePrefix + ": ";
            var message = Wording.CatchUpMessage(held.Select(p => (p.Title.StartsWith(prefix, StringComparison.Ordinal) ? p.Title[prefix.Length..] : p.Title, p.Message)));
            await send(new Push(ctx.Wording.CatchUpTitle, $"Off ~{hours}h. {message}", ctx.Wording.CatchUpTag), ct);
        }
        state.LastOkTs = ctx.Now;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(ctx.Options.PollIntervalSeconds);
        var w = ctx.Wording;
        int failures = 0;
        bool alerted = false, authAlerted = false;
        Log.Info($"polling every {interval.TotalSeconds:0}s");
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                await PollOnceAsync(ctx, takeDismissed(), send, ct);
                ctx.State.Save(statePath);
                if (failures > 0 || alerted)
                {
                    Log.Info($"recovered after {failures} failed poll(s)");
                }
                if (authAlerted && OnAuthProblem is not null)
                {
                    await OnAuthProblem(null, ct);
                }
                failures = 0;
                alerted = authAlerted = false;
                wait = interval;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (AuthException e)
            {
                ctx.State.Save(statePath);
                Log.Error($"auth error: {e.Message}");
                if (!authAlerted)
                {
                    await TryAsync("auth alert", () => send(new Push(w.WatchTitle, "sign-in expired, paste a new token in the add-on options", w.WatchTag), ct));
                    if (OnAuthProblem is not null)
                    {
                        await TryAsync("auth notification", () => OnAuthProblem(e.Message, ct));
                    }
                    authAlerted = true;
                }
                wait = TimeSpan.FromMinutes(30);
            }
            catch (Exception e)
            {
                ctx.State.Save(statePath); // pushes already sent stay recorded
                failures++;
                Log.Warn($"poll failed ({failures}): {e.GetType().Name}: {e.Message}");
                if (failures == 5 && !alerted)
                {
                    alerted = await TryAsync("failure alert", () => send(new Push(w.WatchTitle, "lost track, check manually", w.WatchTag), ct));
                }
                wait = Backoff(interval, failures, (e as ApiException)?.RetryAfter);
            }
            try
            {
                await Task.Delay(wait, ctx.Clock, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        Log.Info("stopped");
    }

    internal static TimeSpan Backoff(TimeSpan interval, int failures, TimeSpan? retryAfter)
    {
        var seconds = Math.Min(interval.TotalSeconds * Math.Pow(2, Math.Min(failures, 4)), 1800);
        var wait = TimeSpan.FromSeconds(seconds);
        return retryAfter is { } ra && ra > wait ? ra : wait;
    }

    private static async Task<bool> TryAsync(string what, Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Warn($"could not send the {what}: {e.GetType().Name}");
            return false;
        }
    }
}
