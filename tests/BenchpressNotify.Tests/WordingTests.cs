using System.Text.Json;
using BenchpressNotify.Benchpress;
using BenchpressNotify.Polling;

namespace BenchpressNotify.Tests;

public class WordingTests
{
    private static readonly Wording W = new("CQ", "claude-cq");

    [Theory]
    [InlineData("feature-gomplate-tocsv-maps", "feature-gomplate-tocsv-maps")]
    [InlineData("Harness: feature-x_1.2", "feature-x_1.2")]
    [InlineData("Some free text title", "task")]
    [InlineData("", "task")]
    [InlineData(null, "task")]
    public void Slugify(string? title, string expected) => Assert.Equal(expected, Wording.Slugify(title));

    [Fact]
    public void Slugify_rejects_long_titles() => Assert.Equal("task", Wording.Slugify(new string('a', 81)));

    [Fact]
    public void Summarize_calibration_ok() =>
        Assert.Equal("calibration done: baseline fails, oracle passes",
            Wording.Summarize([("baseline", "failed"), ("oracle", "passed")]));

    [Fact]
    public void Summarize_calibration_unexpected() =>
        Assert.Equal("calibration: baseline passed, oracle passed. Needs a look.",
            Wording.Summarize([("baseline", "passed"), ("oracle", "passed")]));

    [Fact]
    public void Summarize_calibration_errors() =>
        Assert.Equal("calibration: 2 platform errors. Needs a look.",
            Wording.Summarize([("baseline", "error"), ("oracle", "error")]));

    [Fact]
    public void Summarize_runs() =>
        Assert.Equal("5 runs done: 3 pass, 1 fail, 1 timed out",
            Wording.Summarize([("model", "passed"), ("model", "passed"), ("model", "passed"), ("model", "failed"), ("model", "timed_out")]));

    [Fact]
    public void Summarize_runs_with_errors() =>
        Assert.Equal("2 runs done: 1 pass, 0 fail, 1 platform error. Needs a look.",
            Wording.Summarize([("model", "passed"), ("model", "error")]));

    [Fact]
    public void Summarize_regrade() =>
        Assert.Equal("1 regrade done: 1 pass, 0 fail", Wording.Summarize([("regrade", "passed")]));

    private static FeedItem Feed(string kind, string? decision = null, string? area = null) =>
        new("n1", kind, Task: new FeedTask("feature-a"), Area: area,
            Details: decision is null ? null : new FeedDetails(JsonDocument.Parse($"\"{decision}\"").RootElement));

    [Theory]
    [InlineData("approve", "approved")]
    [InlineData("request_fixes", "changes requested. Needs a look.")]
    [InlineData("reject", "rejected. Needs a look.")]
    [InlineData("something_new", "review decided. Needs a look.")]
    public void DescribeFeed_decisions(string decision, string message)
    {
        var p = W.DescribeFeed(Feed("review_decided", decision));
        Assert.Equal(new Push("CQ: feature-a", message, "claude-cq-review-feature-a"), p);
    }

    [Fact]
    public void DescribeFeed_labels_and_area()
    {
        Assert.Equal(new Push("CQ: feature-a", "new reviewer comment", "claude-cq-review-feature-a"), W.DescribeFeed(Feed("comment")));
        Assert.Equal(new Push("CQ: feature-a", "brand new kind", "claude-cq-runs-feature-a"), W.DescribeFeed(Feed("brand_new_kind", area: "runs")));
        Assert.Equal("update", W.DescribeFeed(Feed("weird kind!")).Message);
    }

    [Fact]
    public void CatchUp_groups_decisions_and_counts_the_rest() =>
        Assert.Equal("approved: a, b; changes requested: c; 2 other updates. Check Benchpress.",
            Wording.CatchUpMessage([("a", "approved"), ("b", "approved"), ("a", "approved"), ("c", "changes requested. Needs a look."),
                ("d", "new reviewer comment"), ("e", "3 runs done: 3 pass, 0 fail")]));
}
