using System.Text.Json.Nodes;
using BenchpressNotify.Benchpress;

namespace BenchpressNotify.Polling;

/// <summary>One push. <c>Message == "clear_notification"</c> removes the notification with that tag.</summary>
public sealed record Push(string Title, string Message, string Tag, JsonObject? Extra = null)
{
    public const string ClearMessage = "clear_notification";
    public bool IsClear => Message == ClearMessage;
}

public delegate Task PushSender(Push push, CancellationToken ct);

/// <summary>
/// Notification wording. Privacy (NOTIFICATIONS.md): only slugs, statuses and counts, never free text
/// (ticket text, comments, reviewer names) and never tokens.
/// </summary>
public sealed class Wording(string titlePrefix, string group)
{
    public string Title(string slug) => $"{titlePrefix}: {slug}";
    public string QueuedTitle(int? position, string slug) => $"{titlePrefix} #{position}: {slug}";
    public string StateTitle(string slug, string what) => $"{titlePrefix}: {slug} · {what}";
    public string RunsTag(string slug) => $"{group}-runs-{slug}";
    public string ReviewTag(string slug) => $"{group}-review-{slug}";
    public string WatchTag => $"{group}-bp-watch";
    public string CatchUpTag => $"{group}-catchup";
    public string WatchTitle => $"{titlePrefix}: Benchpress watch";
    public string CatchUpTitle => $"{titlePrefix}: catch-up";
    public string Group => group;

    public static string Slugify(string? title)
    {
        title = (title ?? "").Trim();
        if (title.StartsWith("Harness:", StringComparison.Ordinal))
        {
            title = title["Harness:".Length..].Trim();
        }
        return title.Length is > 0 and <= 80 && title.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')
            ? title
            : "task";
    }

    private static string Plural(int n) => n > 1 ? "s" : "";

    /// <summary>One line for a launch whose runs have all settled.</summary>
    public static string Summarize(IReadOnlyCollection<(string? Kind, string? Status)> runs)
    {
        var kinds = runs.Select(r => r.Kind ?? "").ToHashSet();
        var count = runs.GroupBy(r => r.Status ?? "").ToDictionary(g => g.Key, g => g.Count());
        var errs = count.GetValueOrDefault("error");
        if (kinds.IsSubsetOf(["baseline", "oracle"]))
        {
            var st = new Dictionary<string, string?>();
            foreach (var r in runs)
            {
                st[r.Kind ?? ""] = r.Status;
            }
            if (errs > 0)
            {
                return $"calibration: {errs} platform error{Plural(errs)}. Needs a look.";
            }
            if (st.GetValueOrDefault("baseline") == "failed" && st.GetValueOrDefault("oracle") == "passed")
            {
                return "calibration done: baseline fails, oracle passes";
            }
            return $"calibration: baseline {st.GetValueOrDefault("baseline") ?? "-"}, oracle {st.GetValueOrDefault("oracle") ?? "-"}. Needs a look.";
        }
        var label = kinds.SetEquals(["regrade"]) ? "regrade" : "runs";
        var parts = new List<string> { $"{count.GetValueOrDefault("passed")} pass", $"{count.GetValueOrDefault("failed")} fail" };
        if (errs > 0)
        {
            parts.Add($"{errs} platform error{Plural(errs)}");
        }
        foreach (var k in count.Keys.Where(k => k is not ("passed" or "failed" or "error")).Order(StringComparer.Ordinal))
        {
            parts.Add($"{count[k]} {k.Replace('_', ' ')}");
        }
        return $"{runs.Count} {label} done: " + string.Join(", ", parts) + (errs > 0 ? ". Needs a look." : "");
    }

    /// <summary>Benchpress sends approve / request_fixes / reject.</summary>
    public static readonly IReadOnlyDictionary<string, string> Decisions = new Dictionary<string, string>
    {
        ["approve"] = "approved",
        ["approved"] = "approved",
        ["request_fixes"] = "changes requested",
        ["request_changes"] = "changes requested",
        ["changes_requested"] = "changes requested",
        ["reject"] = "rejected",
        ["rejected"] = "rejected",
    };

    public static readonly IReadOnlyDictionary<string, string> FeedLabels = new Dictionary<string, string>
    {
        ["comment"] = "new reviewer comment",
        ["review_sent"] = "review sent",
        ["review_withdrawn"] = "review withdrawn",
        ["reviewer_assigned"] = "reviewer assigned",
        ["reviewer_unassigned"] = "reviewer unassigned",
        ["review_submit_reminder"] = "submit reminder",
        ["pack_qualified"] = "pack qualified",
        ["prompt_check_ready"] = "prompt check ready",
        ["verifier_check_ready"] = "verifier check ready",
    };

    /// <summary>The push for a feed item (not launch_finished / run_paused).</summary>
    public Push DescribeFeed(FeedItem item)
    {
        var slug = Slugify(item.Task?.Title);
        var kind = item.Kind ?? "";
        if (kind == "review_decided")
        {
            var dec = Decisions.GetValueOrDefault(item.Details?.DecisionText.ToLowerInvariant() ?? "", "review decided");
            return new Push(Title(slug), dec + (dec == "approved" ? "" : ". Needs a look."), ReviewTag(slug));
        }
        var bare = kind.Replace("_", "");
        var label = FeedLabels.GetValueOrDefault(kind)
            ?? (bare.Length > 0 && bare.All(char.IsLetterOrDigit) ? kind.Replace('_', ' ') : "update");
        var tag = item.Area == "runs" ? RunsTag(slug) : ReviewTag(slug);
        return new Push(Title(slug), label, tag);
    }

    /// <summary>One line for what piled up while the poller was away: review decisions by name, the rest counted.</summary>
    public static string CatchUpMessage(IEnumerable<(string Slug, string Message)> held)
    {
        var decisionLabels = Decisions.Values.ToHashSet();
        var byLabel = new List<(string Label, List<string> Slugs)>();
        var other = 0;
        foreach (var (slug, msg) in held)
        {
            var first = msg.Split('.')[0];
            if (decisionLabels.Contains(first))
            {
                var entry = byLabel.FirstOrDefault(e => e.Label == first);
                if (entry.Slugs is null)
                {
                    entry = (first, []);
                    byLabel.Add(entry);
                }
                if (!entry.Slugs.Contains(slug))
                {
                    entry.Slugs.Add(slug);
                }
            }
            else
            {
                other++;
            }
        }
        var parts = byLabel.Select(e => $"{e.Label}: {string.Join(", ", e.Slugs)}").ToList();
        if (other > 0)
        {
            parts.Add($"{other} other update{(other != 1 ? "s" : "")}");
        }
        return string.Join("; ", parts) + ". Check Benchpress.";
    }
}
