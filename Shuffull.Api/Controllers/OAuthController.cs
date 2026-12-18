using System.Net;
using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Nut.Results;
using Shuffull.Api.Configuration;
using Shuffull.Api.Services.OAuth;
using Shuffull.Core.Errors;
using Shuffull.Core.Features.OAuth;
using Shuffull.Core.Features.OAuth.IssueOAuthGrant;
using Shuffull.Core.Features.OAuth.RefreshOAuthGrant;
using Shuffull.Core.Features.Users.AuthenticateUser;
using Shuffull.Core.Tools;

namespace Shuffull.Api.Controllers;

/// <summary>
/// A small OAuth 2.0 authorization-code server (RFC 6749, with optional PKCE S256), so the Alexa skill can link a
/// user's Shuffull account (Shuffull#157). Only clients in <see cref="OAuthConfiguration"/> are served.
///
/// <list type="bullet">
/// <item><c>GET /oauth/authorize</c> shows a sign-in page; <c>POST</c> checks the username and password exactly as
/// the app's login does and sends the browser back to the client's redirect URI with a one-time code.</item>
/// <item><c>POST /oauth/token</c> swaps that code, or a refresh token, for a one-hour access token (the ordinary
/// Shuffull JWT) and a long-lived refresh token.</item>
/// </list>
///
/// <para>A bad client id or redirect URI gets an error page, never a redirect: sending the browser to an address the
/// client didn't register would hand someone else the code.</para>
/// </summary>
[Route("oauth")]
public class OAuthController(IMediator mediator, IConfiguration configuration, OAuthCodeStore codes, ILogger<OAuthController> logger)
    : ControllerBase
{
    private readonly OAuthConfiguration _config = OAuthConfiguration.Load(configuration);

    [HttpGet("authorize")]
    public IActionResult Authorize(
        [FromQuery(Name = "response_type")] string? responseType,
        [FromQuery(Name = "client_id")] string? clientId,
        [FromQuery(Name = "redirect_uri")] string? redirectUri,
        [FromQuery(Name = "state")] string? state,
        [FromQuery(Name = "code_challenge")] string? codeChallenge,
        [FromQuery(Name = "code_challenge_method")] string? codeChallengeMethod)
    {
        var request = new AuthorizeRequest(responseType, clientId, redirectUri, state, codeChallenge, codeChallengeMethod);
        return CheckAuthorizeRequest(request, out var client) ?? SignInPage(request, client!, error: null);
    }

    [HttpPost("authorize")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> SignIn(
        [FromForm(Name = "response_type")] string? responseType,
        [FromForm(Name = "client_id")] string? clientId,
        [FromForm(Name = "redirect_uri")] string? redirectUri,
        [FromForm(Name = "state")] string? state,
        [FromForm(Name = "code_challenge")] string? codeChallenge,
        [FromForm(Name = "code_challenge_method")] string? codeChallengeMethod,
        [FromForm(Name = "username")] string? username,
        [FromForm(Name = "password")] string? password,
        CancellationToken cancellationToken)
    {
        var request = new AuthorizeRequest(responseType, clientId, redirectUri, state, codeChallenge, codeChallengeMethod);
        var rejected = CheckAuthorizeRequest(request, out var client);
        if (rejected is not null)
        {
            return rejected;
        }

        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
        {
            return SignInPage(request, client!, "Enter your Shuffull username and password.", username);
        }

        // The app hashes "username;password" before sending it (ShuffullApp app/services/auth), untrimmed; the
        // login handler then checks that hash. Doing the same here keeps one password check for both.
        var result = await mediator.Send(
            new AuthenticateUserCommand(username, Hasher.Argon2Hash($"{username};{password}")), cancellationToken);
        if (result.IsError)
        {
            return SignInPage(request, client!, "That username and password didn't match.", username);
        }

        var code = codes.Issue(result.Get().User.UserId, client!.ClientId, request.RedirectUri!, request.CodeChallenge);
        return Redirect(QueryHelpers.AddQueryString(request.RedirectUri!, WithState(request.State, ("code", code))));
    }

    [HttpPost("token")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> Token(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";

        var form = await Request.ReadFormAsync(cancellationToken);
        var (clientId, clientSecret, usedBasic) = ClientCredentials(form);
        var client = _config.Find(clientId);
        if (client is null || !SecretMatches(client.ClientSecret, clientSecret))
        {
            if (usedBasic)
            {
                Response.Headers.WWWAuthenticate = "Basic realm=\"shuffull\"";
            }
            return TokenError(StatusCodes.Status401Unauthorized, "invalid_client", "Unknown client or wrong secret.");
        }

        switch (form["grant_type"].ToString())
        {
            case "authorization_code":
            {
                var userId = codes.Redeem(form["code"], client.ClientId, form["redirect_uri"], form["code_verifier"]);
                if (userId is null)
                {
                    return TokenError(StatusCodes.Status400BadRequest, "invalid_grant", "The code is invalid, expired or already used.");
                }
                var issued = await mediator.Send(new IssueOAuthGrantCommand(userId, client.ClientId), cancellationToken);
                return TokenResult(issued, client.ClientId, "The account no longer exists.");
            }
            case "refresh_token":
            {
                var refreshed = await mediator.Send(
                    new RefreshOAuthGrantCommand(form["refresh_token"].ToString(), client.ClientId), cancellationToken);
                return TokenResult(refreshed, client.ClientId, "The link was revoked or the password changed. Link the account again.");
            }
            case "":
                return TokenError(StatusCodes.Status400BadRequest, "invalid_request", "grant_type is required.");
            default:
                return TokenError(StatusCodes.Status400BadRequest, "unsupported_grant_type", "Use authorization_code or refresh_token.");
        }
    }

    private sealed record AuthorizeRequest(
        string? ResponseType, string? ClientId, string? RedirectUri, string? State, string? CodeChallenge, string? CodeChallengeMethod);

    /// <summary>Null when the request may proceed; otherwise the response to send.</summary>
    private IActionResult? CheckAuthorizeRequest(AuthorizeRequest request, out OAuthClient? client)
    {
        client = _config.Find(request.ClientId);
        if (client is null || !client.AllowsRedirect(request.RedirectUri))
        {
            return ErrorPage("This link request isn't from an app Shuffull knows, so it was stopped. Start linking again from the app.");
        }

        // From here the redirect URI is the client's own, so errors go back to it, as RFC 6749 4.1.2.1 says.
        if (request.ResponseType != "code")
        {
            return RedirectWithError(request, "unsupported_response_type");
        }
        // Only S256: "plain" (also the default when a challenge comes without a method) protects nothing.
        if (request.CodeChallenge is not null && request.CodeChallengeMethod != "S256"
            || request.CodeChallenge is null && request.CodeChallengeMethod is not null)
        {
            return RedirectWithError(request, "invalid_request");
        }
        return null;
    }

    private IActionResult RedirectWithError(AuthorizeRequest request, string error) =>
        Redirect(QueryHelpers.AddQueryString(request.RedirectUri!, WithState(request.State, ("error", error))));

    private static IEnumerable<KeyValuePair<string, string?>> WithState(string? state, (string Key, string Value) first)
    {
        yield return new(first.Key, first.Value);
        if (!string.IsNullOrEmpty(state))
        {
            yield return new("state", state);
        }
    }

    /// <summary>HTTP Basic (RFC 6749 2.3.1, both parts form-encoded) or <c>client_id</c>/<c>client_secret</c> in the body.</summary>
    private (string? Id, string? Secret, bool UsedBasic) ClientCredentials(IFormCollection form)
    {
        var header = Request.Headers.Authorization.ToString();
        if (header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..].Trim()));
                var colon = decoded.IndexOf(':');
                if (colon > 0)
                {
                    return (WebUtility.UrlDecode(decoded[..colon]), WebUtility.UrlDecode(decoded[(colon + 1)..]), true);
                }
            }
            catch (FormatException)
            {
            }
            return (null, null, true);
        }
        return (form["client_id"].ToString(), form["client_secret"].ToString(), false);
    }

    private static bool SecretMatches(string expected, string? actual) =>
        actual is not null && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));

    /// <summary>
    /// The tokens, or the OAuth error for a refusal. The caller gets <paramref name="refusal"/>; the log gets the real
    /// reason. A server fault is a 500, so Alexa retries instead of dropping the link.
    /// </summary>
    private IActionResult TokenResult(Result<OAuthTokenResponse> result, string clientId, string refusal)
    {
        if (result.IsOk)
        {
            return new JsonResult(result.Get());
        }

        var error = result.GetError();
        if (ResultErrors.KindOf(error) is ErrorKind.ServerFault or ErrorKind.Unavailable)
        {
            logger.LogError(error, "OAuth token request from client {ClientId} failed", clientId);
            return TokenError(StatusCodes.Status500InternalServerError, "server_error", "Try again shortly.");
        }

        logger.LogInformation("OAuth token request from client {ClientId} refused: {Reason}", clientId, error.Message);
        return TokenError(StatusCodes.Status400BadRequest, "invalid_grant", refusal);
    }

    private JsonResult TokenError(int status, string error, string description) =>
        new(new Dictionary<string, string> { ["error"] = error, ["error_description"] = description }) { StatusCode = status };

    private ContentResult SignInPage(AuthorizeRequest request, OAuthClient client, string? error, string? username = null)
    {
        var hidden = new StringBuilder();
        foreach (var (name, value) in new[]
                 {
                     ("response_type", request.ResponseType), ("client_id", request.ClientId), ("redirect_uri", request.RedirectUri),
                     ("state", request.State), ("code_challenge", request.CodeChallenge), ("code_challenge_method", request.CodeChallengeMethod),
                 })
        {
            if (value is not null)
            {
                hidden.Append($"<input type=\"hidden\" name=\"{name}\" value=\"{Html(value)}\">");
            }
        }

        var appName = Html(string.IsNullOrWhiteSpace(client.Name) ? client.ClientId : client.Name);
        var errorHtml = error is null ? "" : $"<p class=\"error\" role=\"alert\">{Html(error)}</p>";
        var body = $"""
            <h1>Link {appName} to Shuffull</h1>
            <p>Sign in with your Shuffull account. {appName} will be able to play your library and playlists.</p>
            {errorHtml}
            <form method="post" action="authorize">
              {hidden}
              <label>Username <input name="username" autocomplete="username" autocapitalize="none" value="{Html(username ?? "")}" required autofocus></label>
              <label>Password <input name="password" type="password" autocomplete="current-password" required></label>
              <button type="submit">Sign in and link</button>
            </form>
            """;
        return Page(body, StatusCodes.Status200OK);
    }

    private ContentResult ErrorPage(string message) =>
        Page($"<h1>Can't link this account</h1><p class=\"error\">{Html(message)}</p>", StatusCodes.Status400BadRequest);

    private ContentResult Page(string body, int status)
    {
        // A sign-in page: never framed (clickjacking), never cached, never leaks its query (state, challenge) onward.
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XFrameOptions = "DENY";
        // No form-action: browsers apply it to the redirect after the POST too, which would block the hop back to Alexa.
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return new ContentResult
        {
            StatusCode = status,
            ContentType = "text/html; charset=utf-8",
            Content = $$"""
                <!DOCTYPE html>
                <html lang="en">
                <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Shuffull sign-in</title>
                <style>
                  body { font-family: system-ui, sans-serif; max-width: 26rem; margin: 3rem auto; padding: 0 1rem; color: #1a1a1a; }
                  h1 { font-size: 1.4rem; }
                  label { display: block; margin: 1rem 0; font-weight: 600; }
                  input:not([type=hidden]) { display: block; width: 100%; box-sizing: border-box; margin-top: .3rem; padding: .6rem; font-size: 1rem; }
                  button { width: 100%; padding: .7rem; font-size: 1rem; font-weight: 600; border: 0; border-radius: .4rem; background: #5b3cc4; color: #fff; }
                  .error { color: #b00020; }
                </style>
                </head>
                <body>
                {{body}}
                </body>
                </html>
                """,
        };
    }

    private static string Html(string value) => WebUtility.HtmlEncode(value);
}
