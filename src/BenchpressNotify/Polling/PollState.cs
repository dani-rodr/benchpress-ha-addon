using System.Text.Json.Serialization;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Polling;

/// <summary>Everything the poller remembers between polls (data dir state.json). Same keys as bp-notify.py.</summary>
public sealed class PollState
{
    public const int SeenCap = 3000;

    public string? MonitorCursor { get; set; }
    /// <summary>task id -> slug.</summary>
    public Dictionary<string, string> Titles { get; set; } = [];
    /// <summary>Active (not yet settled and pushed) runs by run id.</summary>
    public Dictionary<string, TrackedRun> Runs { get; set; } = [];
    /// <summary>Our own user id (assignee of the monitored tasks): our own feed actions are not pushed.</summary>
    public string? Me { get; set; }
    public List<string> SentRuns { get; set; } = [];
    public List<string> Seen { get; set; } = [];
    public bool Seeded { get; set; }
    public long? LastOkTs { get; set; }
    /// <summary>Live countdowns shown on the phone, by slug.</summary>
    public Dictionary<string, EtaState> Eta { get; set; } = [];
    /// <summary>Countdowns dismissed on the phone (slug -> unix time); they stay off until that task's runs finish.</summary>
    public Dictionary<string, long> Dismissed { get; set; } = [];

    public string SlugFor(string? taskId) => taskId is not null && Titles.TryGetValue(taskId, out var s) ? s : "task";

    public static PollState Load(string path) => JsonFile.Read(path, StateJsonContext.Default.PollState) ?? new PollState();

    public void Save(string path) => JsonFile.Write(path, this, StateJsonContext.Default.PollState);

    public PollState Clone() =>
        System.Text.Json.JsonSerializer.Deserialize(
            System.Text.Json.JsonSerializer.Serialize(this, StateJsonContext.Default.PollState),
            StateJsonContext.Default.PollState)!;
}

public sealed class TrackedRun
{
    public string Task { get; set; } = "";
    public string? Kind { get; set; }
    public string? Status { get; set; }
    public string? QueuedAt { get; set; }
    public string? Group { get; set; }
    public string? StartedAt { get; set; }
    public int Missing { get; set; }
    public bool PausedSent { get; set; }
}

public sealed class EtaState
{
    /// <summary>Last known estimated start (unix seconds); kept for the short queue holds that come without one.</summary>
    public long? Start { get; set; }
    /// <summary>What was last pushed, so unchanged countdowns are not re-sent.</summary>
    public string? Last { get; set; }
    public long Added { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = false)]
[JsonSerializable(typeof(PollState))]
internal sealed partial class StateJsonContext : JsonSerializerContext;
