using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using BenchpressNotify.Shared;

namespace BenchpressNotify.Benchpress;

/// <summary>
/// The Benchpress sign-in kept in the data dir. Refresh tokens rotate (the old one dies on use), so the token pasted
/// into the options only works once: it is copied here on first start, and every rotated token is saved here.
/// Pasting a different token into the options (its hash differs from <c>seeded_from</c>) replaces the stored one.
/// </summary>
public sealed class TokenStore(string path, string optionsClientId, string optionsRefreshToken)
{
    public sealed record Stored(
        [property: JsonPropertyName("client_id")] string ClientId,
        [property: JsonPropertyName("refresh_token")] string RefreshToken,
        [property: JsonPropertyName("seeded_from")] string? SeededFrom);

    public string Path { get; } = path;

    /// <summary>The sign-in to use now, adopting the options' token when it is new.</summary>
    public Stored Load()
    {
        var stored = JsonFile.Read(Path, TokenJsonContext.Default.Stored);
        if (optionsRefreshToken.Length > 0)
        {
            var hash = Hash(optionsRefreshToken);
            if (stored?.SeededFrom != hash)
            {
                if (optionsClientId.Length == 0)
                {
                    throw new AuthException("benchpress_client_id is empty; paste the client id that goes with the token");
                }
                stored = new Stored(optionsClientId, optionsRefreshToken, hash);
                JsonFile.Write(Path, stored, TokenJsonContext.Default.Stored);
                Log.Info("using the Benchpress sign-in from the add-on options");
            }
        }
        if (stored is null || stored.RefreshToken.Length == 0 || stored.ClientId.Length == 0)
        {
            throw new AuthException("no Benchpress sign-in yet; run `mise run auth` on the PC and paste the values into the options");
        }
        return stored;
    }

    /// <summary>Saves a rotated refresh token (before the new access token is used).</summary>
    public void SaveRotated(Stored current, string newRefreshToken)
    {
        JsonFile.Write(Path, current with { RefreshToken = newRefreshToken }, TokenJsonContext.Default.Stored);
    }

    internal static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

[JsonSerializable(typeof(TokenStore.Stored))]
internal sealed partial class TokenJsonContext : JsonSerializerContext;
