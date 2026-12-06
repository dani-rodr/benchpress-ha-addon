using System.Runtime.InteropServices;
using BenchpressNotify;
using BenchpressNotify.Benchpress;
using BenchpressNotify.Config;
using BenchpressNotify.HomeAssistant;
using BenchpressNotify.Polling;
using BenchpressNotify.Shared;

const string Usage = """
    BenchpressNotify: Benchpress -> Home Assistant push notifications

      run [--dry-run]   poll forever and push (the add-on's service); --dry-run prints instead of pushing
      once              one poll on a copy of the state: print what would be pushed; no push, state not saved
      check             test the Benchpress sign-in and the Home Assistant connection; no push
      test-push         send one test notification
      auth              sign in once on the PC and print the values for the add-on options

    Outside the add-on, options come from env vars (BP_CLIENT_ID, BP_REFRESH_TOKEN, BP_NOTIFY_SERVICE, ...),
    files go to BP_DATA_DIR (default ./data), and Home Assistant is reached with HA_URL + HA_TOKEN.
    """;

var command = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? "run";
var dryRun = args.Contains("--dry-run");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; cts.Cancel(); });
var ct = cts.Token;

using var bpHttp = BenchpressApi.CreateHttpClient();

if (command == "auth")
{
    return await AuthCommand.RunAsync(bpHttp, ct);
}
if (command is "help" or "-h" or "--help")
{
    Console.WriteLine(Usage);
    return 0;
}
if (command is not ("run" or "once" or "check" or "test-push"))
{
    Console.Error.WriteLine($"unknown command: {command}\n\n{Usage}");
    return 2;
}

var options = AddonOptions.Load();
var runtime = Runtime.Detect();
Log.MinLevel = Log.Parse(options.LogLevel);
Directory.CreateDirectory(runtime.DataDir);
var statePath = Path.Combine(runtime.DataDir, "state.json");

var tokenStore = new TokenStore(Path.Combine(runtime.DataDir, "benchpress.json"), options.BenchpressClientId, options.BenchpressRefreshToken);
var api = new BenchpressApi(bpHttp, new AccessTokens(new OAuthClient(bpHttp), tokenStore));

using var haHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
var ha = runtime.HasHomeAssistant ? new HaClient(haHttp, runtime.HaBaseUrl!, runtime.HaToken!) : null;
var notifier = ha is null ? null : new HaNotifier(ha, options);

switch (command)
{
    case "once":
        return await OnceAsync();
    case "check":
        return await CheckAsync();
    case "test-push":
        if (notifier is null)
        {
            return NoHomeAssistant();
        }
        await notifier.SendAsync(new Push($"{options.TitlePrefix}: bp-notify", "test push from the Benchpress add-on", new Wording(options.TitlePrefix, options.NotificationGroup).WatchTag), ct);
        return 0;
}

// run
if (notifier is null && !dryRun)
{
    return NoHomeAssistant();
}
if (options.MissingRequired(needNotify: !dryRun) is { } missing)
{
    Log.Error(missing);
    return await IdleAsync();
}
Log.Info($"Benchpress Notify starting ({(dryRun ? "dry run" : $"pushing to notify.{options.NotifyService}")}, project {options.ProjectId}, data {runtime.DataDir})");
try
{
    tokenStore.Load();
}
catch (AuthException e)
{
    // Without a sign-in there is nothing to do; stay up (s6 would just restart us) until options change.
    Log.Error(e.Message);
    if (ha is not null && !dryRun)
    {
        try
        {
            await ha.AuthNotificationAsync(e.Message, ct);
        }
        catch (Exception he) when (he is not OperationCanceledException)
        {
            Log.Warn($"could not create the Home Assistant notification: {he.GetType().Name}");
        }
    }
    return await IdleAsync();
}

PushSender send = dryRun ? HaNotifier.PrintAsync : notifier!.SendAsync;
var wording = new Wording(options.TitlePrefix, options.NotificationGroup);
HaEvents? events = null;
Task eventsTask = Task.CompletedTask;
if (ha is not null && options.LiveCountdown)
{
    events = new HaEvents(HaEvents.WebsocketUrlFor(runtime.HaBaseUrl!, runtime.InAddon), runtime.HaToken!,
        (slug, c) => send(new Push(wording.Title(slug), Push.ClearMessage, wording.RunsTag(slug)), c));
    eventsTask = Task.Run(() => events.RunAsync(ct), ct);
}

var context = new PollContext(api, PollState.Load(statePath), options, TimeProvider.System);
var poller = new Poller(context, statePath, send, () => events?.TakeDismissed() ?? [])
{
    OnAuthProblem = ha is null || dryRun ? null : ha.AuthNotificationAsync,
};
await poller.RunAsync(ct);
try
{
    await eventsTask;
}
catch (OperationCanceledException)
{
}
return 0;

// Nothing to do until the options are fixed; stay up (s6 would just restart us) until stopped.
async Task<int> IdleAsync()
{
    try
    {
        await Task.Delay(Timeout.Infinite, ct);
    }
    catch (OperationCanceledException)
    {
    }
    return 0;
}

int NoHomeAssistant()
{
    Log.Error("no Home Assistant connection: in the add-on SUPERVISOR_TOKEN is set by Home Assistant; locally set HA_URL and HA_TOKEN");
    return 1;
}

async Task<int> OnceAsync()
{
    if (options.MissingRequired(needNotify: false) is { } missing)
    {
        Log.Error(missing);
        return 1;
    }
    var saved = PollState.Load(statePath);
    var state = saved.Clone();
    var ctx = new PollContext(api, state, options, TimeProvider.System);
    var count = 0;
    PushSender printer = (p, c) => { count++; return HaNotifier.PrintAsync(p, c); };
    if (!saved.Seeded)
    {
        Console.WriteLine("no saved state yet: previewing the newest 10 feed items as if they were new");
        var page = await api.NotificationsAsync(null, null, ct);
        state.Seeded = true;
        state.Seen = [.. (page.Items ?? []).Skip(10).Select(i => i.Id)];
    }
    await MonitorReader.ReadAsync(ctx, ct);
    await RunTracker.CheckAsync(ctx, printer, ct);
    await FeedReader.ReadAsync(ctx, printer, ct);
    var active = state.Runs.Values.GroupBy(r => state.SlugFor(r.Task)).OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => $"{g.Key} {g.Count()}");
    Console.WriteLine($"once: {count} push(es) would be sent; tracking active runs: {string.Join(", ", active).DefaultIfEmpty("none")}; state not saved");
    return 0;
}

async Task<int> CheckAsync()
{
    var nav = await api.NavigationAsync(ct);
    Console.WriteLine($"Benchpress: sign-in OK, unread on Benchpress: {nav.UnreadNotifications?.All}");
    Console.WriteLine(ha is null ? "Home Assistant: not configured" : $"Home Assistant REST: HTTP {await ha.PingAsync(ct)}");
    var st = PollState.Load(statePath);
    var lastOk = st.LastOkTs is { } ts ? DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss") : "never";
    Console.WriteLine($"state: last ok poll {lastOk}, active runs tracked {st.Runs.Count}");
    return 0;
}

internal static class StringExtensions
{
    public static string DefaultIfEmpty(this string s, string fallback) => s.Length == 0 ? fallback : s;
}
