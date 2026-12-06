using System.Net;
using System.Security.Cryptography;
using System.Text;
using BenchpressNotify.Benchpress;

namespace BenchpressNotify;

/// <summary>
/// One-time sign-in on the PC: registers a new OAuth client, waits for the browser redirect on localhost:8765,
/// exchanges the code and prints the client id + refresh token to paste into the add-on options. Writes no files.
/// </summary>
public static class AuthCommand
{
    public static async Task<int> RunAsync(HttpClient http, CancellationToken ct)
    {
        var oauth = new OAuthClient(http);
        var clientId = await oauth.RegisterClientAsync($"benchpress-ha-addon ({Environment.MachineName})", ct);
        Console.WriteLine("registered a new OAuth client for the add-on");
        var (verifier, challenge) = OAuthClient.CreatePkce();
        var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var url = OAuthClient.AuthorizeUrlFor(clientId, state, challenge);

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{BenchpressConstants.RedirectPort}/");
        listener.Start();
        Console.WriteLine($"\nOpen this URL in the browser and sign in:\n\n{url}\n");
        Console.WriteLine($"Waiting for the redirect to {BenchpressConstants.RedirectUri} (up to 15 minutes)...");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        Dictionary<string, string> got;
        while (true)
        {
            var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
            if (context.Request.Url?.AbsolutePath != "/callback")
            {
                context.Response.StatusCode = 404;
                context.Response.Close();
                continue;
            }
            var query = context.Request.QueryString;
            got = query.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => query[k] ?? "");
            var reply = Encoding.UTF8.GetBytes(got.ContainsKey("code")
                ? "benchpress-ha-addon: signed in, you can close this tab.\n"
                : "benchpress-ha-addon: sign-in failed, see the terminal.\n");
            context.Response.ContentType = "text/plain";
            await context.Response.OutputStream.WriteAsync(reply, ct);
            context.Response.Close();
            break;
        }

        if (got.GetValueOrDefault("state") != state)
        {
            Console.Error.WriteLine("state mismatch in the redirect; not using it");
            return 1;
        }
        if (!got.TryGetValue("code", out var code))
        {
            Console.Error.WriteLine($"authorization failed: {got.GetValueOrDefault("error")} {got.GetValueOrDefault("error_description")}");
            return 1;
        }
        var tokens = await oauth.ExchangeCodeAsync(clientId, code, verifier, ct);
        if (string.IsNullOrEmpty(tokens.RefreshToken))
        {
            Console.Error.WriteLine("no refresh token returned (offline_access not granted?)");
            return 1;
        }
        Console.WriteLine($"""

            Signed in (scope: {tokens.Scope ?? BenchpressConstants.Scopes}).
            Paste these into the add-on's Configuration tab, save, and restart the add-on:

              benchpress_client_id:     {clientId}
              benchpress_refresh_token: {tokens.RefreshToken}

            The token is single-use (it rotates): don't use it anywhere else, and don't run this twice
            for the same paste. The add-on keeps the rotated tokens in its own /data from then on.
            """);
        return 0;
    }
}
