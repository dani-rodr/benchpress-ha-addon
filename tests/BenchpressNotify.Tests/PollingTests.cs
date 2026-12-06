using BenchpressNotify.Benchpress;
using BenchpressNotify.Polling;

namespace BenchpressNotify.Tests;

public class MonitorReaderTests
{
    [Fact]
    public async Task Records_titles_me_and_active_runs()
    {
        var h = new Harness();
        h.Api.Monitor.Enqueue(_ => new MonitorDelta(
        [
            new MonitorItem("task", TaskId: "t1", Title: "feature-a", AssigneeId: "me"),
            new MonitorItem("run", Id: "r1", TaskId: "t1", RunKind: "model", Status: "queued", QueuedAt: "q"),
            new MonitorItem("run", Id: "r2", TaskId: "t1", RunKind: "model", Status: "passed"),
        ], "c1", false));
        await MonitorReader.ReadAsync(h.Ctx, TestContext.Current.CancellationToken);
        Assert.Equal("feature-a", h.State.Titles["t1"]);
        Assert.Equal("me", h.State.Me);
        Assert.Equal(["r1"], h.State.Runs.Keys);
        Assert.Equal("c1", h.State.MonitorCursor);
    }

    [Fact]
    public async Task Refused_cursor_takes_a_new_snapshot()
    {
        var h = new Harness();
        h.State.MonitorCursor = "old";
        h.Api.Monitor.Enqueue(_ => throw new ApiException(400));
        h.Api.Monitor.Enqueue(_ => new MonitorDelta([], "fresh", false));
        await MonitorReader.ReadAsync(h.Ctx, TestContext.Current.CancellationToken);
        Assert.Equal(["old", null], h.Api.MonitorCursorsSeen);
        Assert.Equal("fresh", h.State.MonitorCursor);
    }
}

public class RunTrackerTests
{
    [Fact]
    public async Task Pushes_once_when_the_whole_launch_settled()
    {
        var h = new Harness();
        h.State.Titles["t1"] = "feature-a";
        h.TrackRun("r1", "t1");
        h.TrackRun("r2", "t1");
        h.Api.RunStatuses["r1"] = new RunStatus("r1", "passed", "model", "g1");
        h.Api.RunStatuses["r2"] = new RunStatus("r2", "running", "model", "g1");
        await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Empty(h.Sent);

        h.Api.RunStatuses["r2"] = new RunStatus("r2", "failed", "model", "g1");
        await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Equal([new Push("CQ: feature-a", "2 runs done: 1 pass, 1 fail", "claude-cq-runs-feature-a")], h.Sent);
        Assert.Empty(h.State.Runs);
        Assert.Equal(["r1", "r2"], h.State.SentRuns);
    }

    [Fact]
    public async Task Clears_a_shown_countdown_before_done_so_it_alerts()
    {
        var h = new Harness();
        h.State.Titles["t1"] = "feature-a";
        h.State.Eta["feature-a"] = new EtaState { Last = "x" };
        h.TrackRun("r1", "t1");
        h.Api.RunStatuses["r1"] = new RunStatus("r1", "passed", "model", "g1");
        await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Equal([Push.ClearMessage, "1 runs done: 1 pass, 0 fail"], h.Sent.Select(p => p.Message));
        Assert.Empty(h.State.Eta);
    }

    [Fact]
    public async Task Paused_run_pushes_once()
    {
        var h = new Harness();
        h.State.Titles["t1"] = "feature-a";
        h.TrackRun("r1", "t1");
        h.Api.RunStatuses["r1"] = new RunStatus("r1", "paused", "model", "g1");
        await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Equal(["a run paused. Needs a look."], h.Sent.Select(p => p.Message));
    }

    [Fact]
    public async Task Drops_a_run_missing_three_times()
    {
        var h = new Harness();
        h.TrackRun("gone", "t1");
        for (var i = 0; i < 2; i++)
        {
            await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
            Assert.True(h.State.Runs.ContainsKey("gone"));
        }
        await RunTracker.CheckAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Empty(h.State.Runs);
        Assert.Empty(h.Sent);
    }
}

public class FeedReaderTests
{
    private static FeedItem Item(string id, string kind = "comment", string? actor = "reviewer", string? readAt = null, List<FeedRun>? runs = null) =>
        new(id, kind, OccurredAt: $"2026-12-07T09:00:{id.PadLeft(2, '0')}Z", ReadAt: readAt, Actor: new FeedActor(actor),
            Task: new FeedTask("feature-a"), Runs: runs);

    [Fact]
    public async Task First_run_seeds_without_pushing()
    {
        var h = new Harness();
        h.Api.Pages.Add(new NotificationsPage([Item("2"), Item("1")], false));
        await FeedReader.ReadAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Empty(h.Sent);
        Assert.True(h.State.Seeded);
        Assert.Equal(["1", "2"], h.State.Seen);
    }

    [Fact]
    public async Task Pushes_only_new_unread_items_from_others()
    {
        var h = new Harness();
        h.State.Seeded = true;
        h.State.Me = "me";
        h.State.Seen = ["1", "2"];
        h.Api.Pages.Add(new NotificationsPage([Item("5"), Item("4", readAt: "x"), Item("3", actor: "me"), Item("2"), Item("1")], false));
        await FeedReader.ReadAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Single(h.Sent);
        Assert.Equal("new reviewer comment", h.Sent[0].Message);
        Assert.Equal(5, h.State.Seen.Count);
    }

    [Fact]
    public async Task Launch_finished_is_skipped_when_the_tracker_already_pushed_it()
    {
        var h = new Harness();
        h.State.Seeded = true;
        h.State.SentRuns = ["r1"];
        h.TrackRun("r2", "t1");
        h.Api.Pages.Add(new NotificationsPage(
        [
            Item("2", "launch_finished", runs: [new FeedRun("r1", "model", "passed"), new FeedRun("r2", "model", "failed")]),
            Item("1", "launch_finished", runs: [new FeedRun("r9", "model", "passed")]),
        ], false));
        await FeedReader.ReadAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Equal([new Push("CQ: feature-a", "1 runs done: 1 pass, 0 fail", "claude-cq-runs-feature-a")], h.Sent);
        Assert.Contains("r9", h.State.SentRuns);
    }

    [Fact]
    public async Task Pages_back_while_everything_on_the_page_is_new()
    {
        var h = new Harness();
        h.State.Seeded = true;
        h.State.Seen = ["1"];
        h.Api.Pages.Add(new NotificationsPage([Item("4"), Item("3")], true));
        h.Api.Pages.Add(new NotificationsPage([Item("2"), Item("1")], true));
        await FeedReader.ReadAsync(h.Ctx, h.Send, TestContext.Current.CancellationToken);
        Assert.Equal(3, h.Sent.Count);
    }
}

public class CountdownTests
{
    private static Harness Queued(int? ahead = 3, string? from = "2026-12-07T10:30:00Z")
    {
        var h = new Harness();
        h.State.Titles["t1"] = "feature-a";
        h.TrackRun("r1", "t1");
        h.TrackRun("r2", "t1");
        h.Api.RunDetails["r1"] = new RunDetail(new RunQueue(4, ahead, from is null ? null : new ExpectedStart(from, null), null, null));
        return h;
    }

    [Fact]
    public async Task Queued_launch_shows_position_and_eta_once()
    {
        var h = Queued();
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        var p = Assert.Single(h.Sent);
        Assert.Equal("CQ #4: feature-a", p.Title);
        Assert.Equal("2 runs queued, 3 ahead. Starts ~10:30", p.Message);
        Assert.Equal("claude-cq-runs-feature-a", p.Tag);
        Assert.Equal(DateTimeOffset.Parse("2026-12-07T10:30:00Z").ToUnixTimeSeconds(), (long)p.Extra!["when"]!);
        Assert.True((bool)p.Extra["chronometer"]!);
        Assert.Equal("BP_NOTIFY_DISMISS_feature-a", p.Extra["actions"]![1]!["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task Queued_without_eta()
    {
        var h = Queued(ahead: null, from: null);
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Equal("CQ: feature-a · queued", h.Sent[0].Title);
        Assert.Equal("2 runs queued, no ETA yet", h.Sent[0].Message);
    }

    [Fact]
    public async Task Running_shows_counts()
    {
        var h = Queued();
        h.State.Runs["r1"].Status = "running";
        h.State.Runs["r1"].StartedAt = "2026-12-07T09:45:00Z";
        h.State.Runs["r2"].Status = "passed";
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Equal("CQ: feature-a · running", h.Sent[0].Title);
        Assert.Equal("1 running, 1/2 done. Started 09:45", h.Sent[0].Message);
    }

    [Fact]
    public async Task Dismissed_stays_off_until_runs_finish()
    {
        var h = Queued();
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        h.Sent.Clear();
        await Countdown.UpdateAsync(h.Ctx, ["feature-a"], h.Send, TestContext.Current.CancellationToken);
        h.Api.RunDetails["r1"] = new RunDetail(new RunQueue(1, 0, new ExpectedStart("2026-12-07T10:05:00Z", null), null, null));
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Empty(h.Sent);

        h.State.Runs.Clear(); // launch done
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Empty(h.State.Dismissed);
        h.TrackRun("r3", "t1");
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Single(h.Sent); // next launch gets a countdown again
    }

    [Fact]
    public async Task Clears_when_runs_leave_the_tracker_and_after_24h()
    {
        var h = Queued();
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        h.State.Runs.Clear();
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Equal(Push.ClearMessage, h.Sent[^1].Message);
        Assert.Empty(h.State.Eta);

        var old = Queued();
        await Countdown.UpdateAsync(old.Ctx, [], old.Send, TestContext.Current.CancellationToken);
        old.Clock.Advance(TimeSpan.FromHours(25));
        await Countdown.UpdateAsync(old.Ctx, [], old.Send, TestContext.Current.CancellationToken);
        Assert.Equal(Push.ClearMessage, old.Sent[^1].Message);
        Assert.True(old.State.Dismissed.ContainsKey("feature-a"));
    }

    [Fact]
    public async Task Off_when_disabled()
    {
        var h = new Harness { Options = new Config.AddonOptions { LiveCountdown = false } };
        h.State.Titles["t1"] = "feature-a";
        h.TrackRun("r1", "t1");
        await Countdown.UpdateAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        Assert.Empty(h.Sent);
    }
}

public class PollerTests
{
    [Fact]
    public async Task Away_for_hours_folds_everything_into_one_catch_up()
    {
        var h = new Harness();
        h.State.Seeded = true;
        h.State.LastOkTs = h.Clock.GetUtcNow().ToUnixTimeSeconds() - 5 * 3600;
        h.Api.Pages.Add(new NotificationsPage(
        [
            new FeedItem("2", "review_decided", "2026-12-07T09:00:02Z", Task: new FeedTask("feature-b"),
                Details: new FeedDetails(System.Text.Json.JsonDocument.Parse("\"approve\"").RootElement)),
            new FeedItem("1", "comment", "2026-12-07T09:00:01Z", Task: new FeedTask("feature-a")),
        ], false));
        await Poller.PollOnceAsync(h.Ctx, [], h.Send, TestContext.Current.CancellationToken);
        var p = Assert.Single(h.Sent);
        Assert.Equal(new Push("CQ: catch-up", "Off ~5h. approved: feature-b; 1 other update. Check Benchpress.", "claude-cq-catchup"), p);
        Assert.Equal(h.Clock.GetUtcNow().ToUnixTimeSeconds(), h.State.LastOkTs);
    }

    [Theory]
    [InlineData(1, null, 360)]
    [InlineData(4, null, 1800)]
    [InlineData(9, null, 1800)]
    [InlineData(1, 900, 900)]
    public void Backoff(int failures, int? retryAfter, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected),
            Poller.Backoff(TimeSpan.FromSeconds(180), failures, retryAfter is null ? null : TimeSpan.FromSeconds(retryAfter.Value)));
}
