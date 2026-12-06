using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BenchpressNotify.Benchpress;
using BenchpressNotify.Config;
using BenchpressNotify.HomeAssistant;
using BenchpressNotify.Polling;

namespace BenchpressNotify.Tests;

public class AddonOptionsTests
{
    private static string RepoFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, name);
            if (File.Exists(path) && File.Exists(Path.Combine(dir.FullName, "BenchpressNotify.slnx")))
            {
                return path;
            }
        }
        throw new FileNotFoundException(name);
    }

    /// <summary>The `options:` block of config.yaml as key -> raw scalar (unquoted).</summary>
    private static Dictionary<string, string> YamlOptions()
    {
        var result = new Dictionary<string, string>();
        var inOptions = false;
        foreach (var line in File.ReadAllLines(RepoFile("config.yaml")))
        {
            if (!line.StartsWith(' '))
            {
                inOptions = line.TrimEnd() == "options:";
                continue;
            }
            var m = Regex.Match(line, @"^  ([a-z_]+):\s*(.*)$");
            if (inOptions && m.Success)
            {
                result[m.Groups[1].Value] = m.Groups[2].Value.Trim().Trim('"');
            }
        }
        return result;
    }

    [Fact]
    public void Config_yaml_defaults_match_the_code()
    {
        var yaml = YamlOptions();
        var code = JsonSerializer.SerializeToElement(new AddonOptions(), ConfigJsonContext.Default.AddonOptions);
        var codeKeys = code.EnumerateObject().Select(p => p.Name).Order().ToList();
        Assert.Equal(codeKeys, yaml.Keys.Order().ToList());
        Assert.Equal(codeKeys, AddonOptions.EnvNames.Keys.Order().ToList());
        foreach (var p in code.EnumerateObject())
        {
            var expected = p.Value.ValueKind switch
            {
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => p.Value.ToString(),
            };
            Assert.True(expected == yaml[p.Name], $"{p.Name}: config.yaml has '{yaml[p.Name]}', code has '{expected}'");
        }
    }

    [Fact]
    public void Config_yaml_version_matches_the_assembly_version()
    {
        var yamlVersion = Regex.Match(File.ReadAllText(RepoFile("config.yaml")), "(?m)^version: \"?([^\"\\s]+)\"?").Groups[1].Value;
        var propsVersion = XDocument.Load(RepoFile("Directory.Build.props")).Descendants("Version").Single().Value;
        Assert.Equal(propsVersion, yamlVersion);
    }

    [Fact]
    public void Options_file_is_read_and_normalized()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "options.json");
        File.WriteAllText(path, """{"benchpress_client_id":" abc ","notify_service":"notify.mobile_app_x","poll_interval_seconds":5,"live_countdown":false}""");
        var o = AddonOptions.Load(path);
        Assert.Equal("abc", o.BenchpressClientId);
        Assert.Equal("mobile_app_x", o.NotifyService);
        Assert.Equal(60, o.PollIntervalSeconds);
        Assert.False(o.LiveCountdown);
        Assert.Equal("CQ", o.TitlePrefix);
    }

    [Fact]
    public void Env_fallback_when_there_is_no_options_file()
    {
        var env = new Dictionary<string, string> { ["BP_CLIENT_ID"] = "cid", ["BP_NOTIFY_INTERVAL"] = "300", ["BP_LIVE_COUNTDOWN"] = "false" };
        var o = AddonOptions.Load("/nonexistent/options.json", k => env.GetValueOrDefault(k));
        Assert.Equal("cid", o.BenchpressClientId);
        Assert.Equal(300, o.PollIntervalSeconds);
        Assert.False(o.LiveCountdown);
    }

    [Fact]
    public void Runtime_prefers_the_supervisor()
    {
        var r = Runtime.Detect(k => k == "SUPERVISOR_TOKEN" ? "tok" : null);
        Assert.Equal(new Runtime("/data", "http://supervisor/core", "tok", true), r);
        Assert.Equal("ws://supervisor/core/websocket", HaEvents.WebsocketUrlFor(r.HaBaseUrl!, r.InAddon).ToString());
        Assert.Equal("wss://ha.example:8123/api/websocket", HaEvents.WebsocketUrlFor("https://ha.example:8123", false).ToString());
    }
}

public class TokenStoreTests
{
    private static string TempPath() => Path.Combine(Directory.CreateTempSubdirectory().FullName, "benchpress.json");

    [Fact]
    public void Adopts_the_options_token_then_keeps_the_rotated_one()
    {
        var path = TempPath();
        var store = new TokenStore(path, "client", "seed-token");
        var first = store.Load();
        Assert.Equal(("client", "seed-token"), (first.ClientId, first.RefreshToken));

        store.SaveRotated(first, "rotated-1");
        // Restart with the same (now dead) options token: the rotated one wins.
        var again = new TokenStore(path, "client", "seed-token").Load();
        Assert.Equal("rotated-1", again.RefreshToken);
    }

    [Fact]
    public void A_newly_pasted_token_replaces_the_stored_one()
    {
        var path = TempPath();
        var store = new TokenStore(path, "client", "seed-token");
        store.SaveRotated(store.Load(), "rotated-1");
        var fresh = new TokenStore(path, "client2", "new-paste").Load();
        Assert.Equal(("client2", "new-paste"), (fresh.ClientId, fresh.RefreshToken));
    }

    [Fact]
    public void No_sign_in_at_all_is_an_auth_error()
    {
        Assert.Throws<AuthException>(() => new TokenStore(TempPath(), "", "").Load());
        Assert.Throws<AuthException>(() => new TokenStore(TempPath(), "", "token-without-client").Load());
    }

    [Fact]
    public void File_does_not_contain_the_seed_in_clear_text_beyond_the_token_itself()
    {
        var path = TempPath();
        new TokenStore(path, "client", "seed-token").Load();
        var json = File.ReadAllText(path);
        Assert.Contains(TokenStore.Hash("seed-token"), json);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }
}

public class HaPayloadTests
{
    [Fact]
    public void Push_payload_matches_bp_notify()
    {
        var p = HaNotifier.Payload(new Push("CQ: a", "approved", "claude-cq-review-a"), new AddonOptions());
        Assert.Equal(
            """{"title":"CQ: a","message":"approved","data":{"tag":"claude-cq-review-a","group":"claude-cq","priority":"high","ttl":0,"clickAction":"app://com.anthropic.claude","icon_url":"https://benchpress.g2i.ai/icons/benchpress-192.png","notification_icon":"mdi:bench-back"}}""",
            p.ToJsonString());
    }

    [Fact]
    public void Clear_payload_only_carries_the_tag() =>
        Assert.Equal("""{"message":"clear_notification","data":{"tag":"t"}}""",
            HaNotifier.Payload(new Push("x", Push.ClearMessage, "t"), new AddonOptions()).ToJsonString());

    [Fact]
    public void Dismiss_action_is_read_from_the_event()
    {
        using var doc = JsonDocument.Parse("""{"id":1,"type":"event","event":{"event_type":"mobile_app_notification_action","data":{"action":"BP_NOTIFY_DISMISS_feature-a"}}}""");
        Assert.Equal("BP_NOTIFY_DISMISS_feature-a", HaEvents.ActionOf(doc.RootElement));
        using var other = JsonDocument.Parse("""{"id":1,"type":"result","success":true}""");
        Assert.Null(HaEvents.ActionOf(other.RootElement));
    }
}
