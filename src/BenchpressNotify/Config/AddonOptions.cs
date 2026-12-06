using System.Text.Json;
using System.Text.Json.Serialization;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Config;

/// <summary>
/// The add-on options (config.yaml `options`). In the add-on they come from /data/options.json; for local runs
/// every option can be set through an environment variable instead (see <see cref="Load"/>).
/// Defaults here must match config.yaml (a unit test checks it).
/// </summary>
public sealed record AddonOptions
{
    [JsonPropertyName("benchpress_client_id")] public string BenchpressClientId { get; init; } = "";
    [JsonPropertyName("benchpress_refresh_token")] public string BenchpressRefreshToken { get; init; } = "";
    [JsonPropertyName("project_id")] public string ProjectId { get; init; } = "";
    [JsonPropertyName("notify_service")] public string NotifyService { get; init; } = "";
    [JsonPropertyName("poll_interval_seconds")] public int PollIntervalSeconds { get; init; } = 180;
    [JsonPropertyName("title_prefix")] public string TitlePrefix { get; init; } = "CQ";
    [JsonPropertyName("notification_group")] public string NotificationGroup { get; init; } = "claude-cq";
    [JsonPropertyName("click_action")] public string ClickAction { get; init; } = "app://com.anthropic.claude";
    [JsonPropertyName("live_countdown")] public bool LiveCountdown { get; init; } = true;
    [JsonPropertyName("log_level")] public string LogLevel { get; init; } = "info";

    public const string AddonOptionsPath = "/data/options.json";

    /// <summary>Env var name for each option, for local runs (`mise run once`).</summary>
    public static readonly IReadOnlyDictionary<string, string> EnvNames = new Dictionary<string, string>
    {
        ["benchpress_client_id"] = "BP_CLIENT_ID",
        ["benchpress_refresh_token"] = "BP_REFRESH_TOKEN",
        ["project_id"] = "BP_PROJECT_ID",
        ["notify_service"] = "BP_NOTIFY_SERVICE",
        ["poll_interval_seconds"] = "BP_NOTIFY_INTERVAL",
        ["title_prefix"] = "BP_TITLE_PREFIX",
        ["notification_group"] = "BP_NOTIFICATION_GROUP",
        ["click_action"] = "BP_CLICK_ACTION",
        ["live_countdown"] = "BP_LIVE_COUNTDOWN",
        ["log_level"] = "BP_LOG_LEVEL",
    };

    public static AddonOptions Load(string optionsPath = AddonOptionsPath, Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var options = File.Exists(optionsPath)
            ? JsonSerializer.Deserialize(File.ReadAllText(optionsPath), ConfigJsonContext.Default.AddonOptions) ?? new AddonOptions()
            : FromEnv(env);
        return options.Normalized();
    }

    internal static AddonOptions FromEnv(Func<string, string?> env)
    {
        var d = new AddonOptions();
        string Str(string key, string fallback) => env(EnvNames[key]) is { Length: > 0 } v ? v : fallback;
        return d with
        {
            BenchpressClientId = Str("benchpress_client_id", d.BenchpressClientId),
            BenchpressRefreshToken = Str("benchpress_refresh_token", d.BenchpressRefreshToken),
            ProjectId = Str("project_id", d.ProjectId),
            NotifyService = Str("notify_service", d.NotifyService),
            PollIntervalSeconds = int.TryParse(env(EnvNames["poll_interval_seconds"]), out var n) ? n : d.PollIntervalSeconds,
            TitlePrefix = Str("title_prefix", d.TitlePrefix),
            NotificationGroup = Str("notification_group", d.NotificationGroup),
            ClickAction = Str("click_action", d.ClickAction),
            LiveCountdown = bool.TryParse(env(EnvNames["live_countdown"]), out var b) ? b : d.LiveCountdown,
            LogLevel = Str("log_level", d.LogLevel),
        };
    }

    /// <summary>What is missing before polling can start (sign-in aside), or null.</summary>
    public string? MissingRequired(bool needNotify)
    {
        var missing = new List<string>();
        if (ProjectId.Length == 0)
        {
            missing.Add("project_id");
        }
        if (needNotify && NotifyService.Length == 0)
        {
            missing.Add("notify_service");
        }
        return missing.Count == 0 ? null : "set " + string.Join(" and ", missing) + " in the add-on options";
    }

    private AddonOptions Normalized()
    {
        // Keys missing from options.json can come back null (despite the initializers): treat them as defaults.
        var d = new AddonOptions();
        return this with
        {
            BenchpressClientId = BenchpressClientId?.Trim() ?? "",
            BenchpressRefreshToken = BenchpressRefreshToken?.Trim() ?? "",
            ProjectId = ProjectId?.Trim() ?? "",
            NotifyService = NotifyService?.Trim().Replace("notify.", "", StringComparison.Ordinal) ?? "",
            LogLevel = string.IsNullOrWhiteSpace(LogLevel) ? d.LogLevel : LogLevel.Trim(),
            PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, 60, 3600),
            TitlePrefix = string.IsNullOrWhiteSpace(TitlePrefix) ? d.TitlePrefix : TitlePrefix.Trim(),
            NotificationGroup = string.IsNullOrWhiteSpace(NotificationGroup) ? d.NotificationGroup : NotificationGroup.Trim(),
            ClickAction = string.IsNullOrWhiteSpace(ClickAction) ? d.ClickAction : ClickAction.Trim(),
        };
    }
}

/// <summary>Where the add-on keeps its files and how it reaches Home Assistant.</summary>
public sealed record Runtime(string DataDir, string? HaBaseUrl, string? HaToken, bool InAddon)
{
    public static Runtime Detect(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var supervisorToken = env("SUPERVISOR_TOKEN");
        if (!string.IsNullOrEmpty(supervisorToken))
        {
            return new Runtime("/data", "http://supervisor/core", supervisorToken, InAddon: true);
        }
        var dataDir = env("BP_DATA_DIR") is { Length: > 0 } d ? d : Path.Combine(Environment.CurrentDirectory, "data");
        var haUrl = env("HA_URL") is { Length: > 0 } u ? u.TrimEnd('/') : null;
        return new Runtime(dataDir, haUrl, env("HA_TOKEN"), InAddon: false);
    }

    public bool HasHomeAssistant => HaBaseUrl is not null && !string.IsNullOrEmpty(HaToken);
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip)]
[JsonSerializable(typeof(AddonOptions))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;
