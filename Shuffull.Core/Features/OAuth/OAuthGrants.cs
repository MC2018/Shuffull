using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Shuffull.Core.Authentication;
using Shuffull.Core.Models.Database;

namespace Shuffull.Core.Features.OAuth;

/// <summary>
/// The rules for a linked app's tokens (Shuffull#157). The access token is a short-lived play-scoped JWT
/// (<see cref="IAuthTokenGenerator.GeneratePlay"/>), so it reads the play queue and nothing else. The refresh token is
/// stored only as a hash in <see cref="OAuthGrant"/>. It stops working once the user changes their password, or after
/// <see cref="IdleLifetime"/> without use.
/// </summary>
public static class OAuthGrants
{
    /// <summary>
    /// A grant unused this long is dead. Alexa refreshes at least hourly while the skill is in use, so only a link the
    /// user dropped (unlinked, disabled the skill, relinked) gets here, and its refresh token shouldn't live forever.
    /// </summary>
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromDays(180);

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    internal static OAuthTokenResponse Response(IAuthTokenGenerator tokens, User user, string refreshToken, DateTime now)
    {
        var access = tokens.GeneratePlay(user, now);
        return new OAuthTokenResponse(access.Token, "bearer", (int)(access.Expiration - now).TotalSeconds, refreshToken);
    }
}

/// <summary>The RFC 6749 token response, field names as the spec spells them.</summary>
public record OAuthTokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string RefreshToken);
