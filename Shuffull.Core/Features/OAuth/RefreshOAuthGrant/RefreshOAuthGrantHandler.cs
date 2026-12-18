using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Authentication;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.OAuth.RefreshOAuthGrant;

/// <summary>
/// Each refusal says why (unknown token, another client's, password changed, unused too long), so the token endpoint
/// can log the cause; the caller is told only that the link must be made again.
/// </summary>
public class RefreshOAuthGrantHandler(ShuffullContext context, IAuthTokenGenerator tokens, TimeProvider timeProvider)
    : IRequestHandler<RefreshOAuthGrantCommand, Result<OAuthTokenResponse>>
{
    public async Task<Result<OAuthTokenResponse>> Handle(RefreshOAuthGrantCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var hash = OAuthGrants.HashToken(request.RefreshToken);
            var grant = await context.OAuthGrants
                .Include(g => g.User)
                .FirstOrDefaultAsync(g => g.RefreshTokenHash == hash, cancellationToken);
            if (grant is null)
            {
                return Refused("The refresh token is unknown or its grant was deleted.");
            }
            if (!string.Equals(grant.ClientId, request.ClientId, StringComparison.Ordinal))
            {
                return Refused($"The refresh token belongs to client {grant.ClientId}, not {request.ClientId}.");
            }
            if (!string.Equals(grant.SecurityStamp, grant.User.SecurityStamp, StringComparison.Ordinal))
            {
                return Refused("The user changed their password after linking.");
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            if (now - grant.LastUsedAt > OAuthGrants.IdleLifetime)
            {
                context.OAuthGrants.Remove(grant);
                await context.SaveChangesAsync(cancellationToken);
                return Refused($"The grant was unused for over {OAuthGrants.IdleLifetime.TotalDays:0} days and is now deleted.");
            }

            grant.LastUsedAt = now;
            await context.SaveChangesAsync(cancellationToken);

            return Result.Ok(OAuthGrants.Response(tokens, grant.User, request.RefreshToken, now));
        }
        catch (Exception ex)
        {
            return Result.Error<OAuthTokenResponse>(ResultErrors.FromException(ex, $"Could not refresh the link. {ex.Message}"));
        }
    }

    private static Result<OAuthTokenResponse> Refused(string reason) =>
        Result.Error<OAuthTokenResponse>(ResultErrors.Forbidden(reason));
}
