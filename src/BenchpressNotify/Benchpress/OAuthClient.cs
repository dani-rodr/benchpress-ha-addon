using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static BenchpressNotify.Benchpress.BenchpressConstants;

namespace BenchpressNotify.Benchpress;

/// <summary>Benchpress's OAuth 2.1 server (public client, PKCE S256, rotating refresh tokens).</summary>
public sealed class OAuthClient(HttpClient http)
{
    public async Task<string> RegisterClientAsync(string clientName, CancellationToken ct)
    {
        var body = new ClientRegistration(clientName, [RedirectUri], ["authorization_code", "refresh_token"], ["code"], "none", Scopes);
        using var resp = await http.PostAsJsonAsync(RegisterUrl, body, BenchpressJsonContext.Default.ClientRegistration, ct);
        var reg = await ReadJsonAsync(resp, BenchpressJsonContext.Default.ClientRegistrationResponse, ct);
        if (!resp.IsSuccessStatusCode || string.IsNullOrEmpty(reg?.ClientId))
        {
            throw new InvalidOperationException($"client registration failed: HTTP {(int)resp.StatusCode}");
        }
        return reg.ClientId;
    }

    public static (string Verifier, string Challenge) CreatePkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    public static string AuthorizeUrlFor(string clientId, string state, string challenge) =>
        AuthorizeUrl + "?" + Query(new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = RedirectUri,
            ["scope"] = Scopes,
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["resource"] = Resource,
        });

    public async Task<TokenResponse> ExchangeCodeAsync(string clientId, string code, string verifier, CancellationToken ct)
    {
        var (status, body) = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["client_id"] = clientId,
            ["code_verifier"] = verifier,
            ["resource"] = Resource,
        }, ct);
        if (status >= 300 || string.IsNullOrEmpty(body?.AccessToken))
        {
            throw new InvalidOperationException($"token exchange failed: HTTP {status} {body?.Error}");
        }
        return body;
    }

    /// <summary>Refresh grant. 400/401 mean the refresh token is dead (<see cref="AuthException"/>).</summary>
    public async Task<TokenResponse> RefreshAsync(string clientId, string refreshToken, CancellationToken ct)
    {
        var (status, body) = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = clientId,
            ["resource"] = Resource,
        }, ct);
        if (status is 400 or 401)
        {
            throw new AuthException($"token refresh refused (HTTP {status}); paste a new sign-in into the add-on options");
        }
        if (status >= 300 || string.IsNullOrEmpty(body?.AccessToken))
        {
            throw new ApiException(status, "token refresh failed");
        }
        return body;
    }

    private async Task<(int Status, TokenResponse? Body)> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        using var resp = await http.PostAsync(TokenUrl, content, ct);
        return ((int)resp.StatusCode, await ReadJsonAsync(resp, BenchpressJsonContext.Default.TokenResponse, ct));
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage resp, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct)
    {
        try
        {
            return await resp.Content.ReadFromJsonAsync(type, ct);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static string Query(IEnumerable<KeyValuePair<string, string>> pairs) =>
        string.Join('&', pairs.Select(p => $"{WebUtility.UrlEncode(p.Key)}={WebUtility.UrlEncode(p.Value)}"));
}

/// <summary>Holds the access token in memory; refreshes (and persists the rotated refresh token) when needed.</summary>
public sealed class AccessTokens(OAuthClient oauth, TokenStore store)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _access;

    public async Task<string> GetAsync(CancellationToken ct) => _access ?? await RefreshAsync(ct);

    public async Task<string> RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = store.Load();
            var tokens = await oauth.RefreshAsync(current.ClientId, current.RefreshToken, ct);
            if (!string.IsNullOrEmpty(tokens.RefreshToken) && tokens.RefreshToken != current.RefreshToken)
            {
                store.SaveRotated(current, tokens.RefreshToken); // rotated: the old one is dead now
            }
            _access = tokens.AccessToken!;
            return _access;
        }
        finally
        {
            _gate.Release();
        }
    }
}
