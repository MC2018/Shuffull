using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Persistence;
using Shuffull.Core.Tools;

namespace Shuffull.Api.Services.OAuth;

/// <summary>
/// Issues the tokens a linked app holds. The access token is the app's JWT, but short-lived (an hour) and scoped to
/// <see cref="JwtHelper.PlayScope"/>, so it reads the play queue and nothing else (no deletes, keeps, likes or
/// uploads). The refresh token is stored only as a hash in <see cref="OAuthGrant"/>. It stops working once the user
/// changes their password, or after <see cref="IdleLifetime"/> without use.
/// </summary>
public class OAuthTokenService(ShuffullContext context, JwtHelper jwtHelper, TimeProvider timeProvider)
{
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// A grant unused this long is dead. Alexa refreshes at least hourly while the skill is in use, so only a link the
    /// user dropped (unlinked, disabled the skill, relinked) gets here, and its refresh token shouldn't live forever.
    /// </summary>
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromDays(180);

    /// <summary>A new link: one grant row per completed sign-in.</summary>
    public async Task<OAuthTokenResponse?> IssueAsync(string userId, string clientId, CancellationToken cancellationToken)
    {
        var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
        if (user is null)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var refreshToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        context.OAuthGrants.Add(new OAuthGrant
        {
            OAuthGrantId = IdGenerator.Generate(),
            UserId = user.UserId,
            ClientId = clientId,
            RefreshTokenHash = HashToken(refreshToken),
            SecurityStamp = user.SecurityStamp,
            CreatedAt = now,
            LastUsedAt = now,
        });
        await context.SaveChangesAsync(cancellationToken);

        return Response(user, refreshToken, now);
    }

    /// <summary>
    /// A fresh access token for a refresh token, or null when it's unknown, belongs to another client, has sat unused
    /// for <see cref="IdleLifetime"/> (the grant is deleted then), or the user has changed their password since. The refresh token itself doesn't rotate: Alexa keeps using the one it has, so a
    /// lost response can't strand the link.
    /// </summary>
    public async Task<OAuthTokenResponse?> RefreshAsync(string? refreshToken, string clientId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return null;
        }

        var hash = HashToken(refreshToken);
        var grant = await context.OAuthGrants
            .Include(g => g.User)
            .FirstOrDefaultAsync(g => g.RefreshTokenHash == hash, cancellationToken);
        if (grant is null
            || !string.Equals(grant.ClientId, clientId, StringComparison.Ordinal)
            || !string.Equals(grant.SecurityStamp, grant.User.SecurityStamp, StringComparison.Ordinal))
        {
            return null;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (now - grant.LastUsedAt > IdleLifetime)
        {
            context.OAuthGrants.Remove(grant);
            await context.SaveChangesAsync(cancellationToken);
            return null;
        }

        grant.LastUsedAt = now;
        await context.SaveChangesAsync(cancellationToken);

        return Response(grant.User, refreshToken, now);
    }

    private OAuthTokenResponse Response(User user, string refreshToken, DateTime now) => new(
        jwtHelper.GenerateJwtToken(user, now, now + AccessTokenLifetime, JwtHelper.PlayScope),
        "bearer",
        (int)AccessTokenLifetime.TotalSeconds,
        refreshToken);

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}

/// <summary>The RFC 6749 token response, field names as the spec spells them.</summary>
public record OAuthTokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string RefreshToken);
