namespace BenchpressNotify.Benchpress;

public static class BenchpressConstants
{
    public const string Base = "https://benchpress.g2i.ai";
    public const string Api = Base + "/api/v1";
    /// <summary>The OAuth resource the tokens are issued for (also accepted by /api/v1).</summary>
    public const string Resource = Base + "/api/mcp";
    public const string RegisterUrl = Base + "/api/auth/mcp/register";
    public const string AuthorizeUrl = Base + "/api/auth/mcp/authorize";
    public const string TokenUrl = Base + "/api/auth/mcp/token";
    public const string Scopes = "openid offline_access read";
    public const int RedirectPort = 8765;
    public const string RedirectUri = "http://localhost:8765/callback";
    public const string UserAgent = "bp-notify-addon/1";
    public const string IconUrl = Base + "/icons/benchpress-192.png";
    /// <summary>Small (status bar) icon: MDI names only.</summary>
    public const string StatusIcon = "mdi:bench-back";

    public static readonly IReadOnlySet<string> TerminalStatuses =
        new HashSet<string> { "passed", "failed", "error", "canceled", "timed_out", "ungraded" };
}

/// <summary>Refresh token missing, expired or revoked: a new sign-in has to be pasted into the options.</summary>
public sealed class AuthException(string message) : Exception(message);

public sealed class ApiException(int status, string? code = null, TimeSpan? retryAfter = null)
    : Exception($"HTTP {status}{(code is null ? "" : " " + code)}")
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
