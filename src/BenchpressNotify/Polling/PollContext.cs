using System.Globalization;
using BenchpressNotify.Benchpress;
using BenchpressNotify.Config;

namespace BenchpressNotify.Polling;

/// <summary>What one poll works with.</summary>
public sealed class PollContext(IBenchpressApi api, PollState state, AddonOptions options, TimeProvider clock)
{
    public IBenchpressApi Api { get; } = api;
    public PollState State { get; } = state;
    public AddonOptions Options { get; } = options;
    public TimeProvider Clock { get; } = clock;
    public Wording Wording { get; } = new(options.TitlePrefix, options.NotificationGroup);

    public long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>ISO 8601 (Z or offset) -> unix seconds.</summary>
    public static long IsoTs(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeSeconds();

    /// <summary>HH:mm in the local (Home Assistant) time zone.</summary>
    public string HhMm(long ts) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(ts), Clock.LocalTimeZone)
            .ToString("HH:mm", CultureInfo.InvariantCulture);
}
