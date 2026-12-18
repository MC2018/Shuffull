using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Authentication;
using Shuffull.Core.Errors;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Persistence;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Features.OAuth.IssueOAuthGrant;

public class IssueOAuthGrantHandler(ShuffullContext context, IAuthTokenGenerator tokens, TimeProvider timeProvider)
    : IRequestHandler<IssueOAuthGrantCommand, Result<OAuthTokenResponse>>
{
    public async Task<Result<OAuthTokenResponse>> Handle(IssueOAuthGrantCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == request.UserId, cancellationToken);
            if (user is null)
            {
                return Result.Error<OAuthTokenResponse>(ResultErrors.NotFound("The account no longer exists."));
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            // Base64url without padding, as RFC 4648 section 5 spells it.
            var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            context.OAuthGrants.Add(new OAuthGrant
            {
                OAuthGrantId = IdGenerator.Generate(),
                UserId = user.UserId,
                ClientId = request.ClientId,
                RefreshTokenHash = OAuthGrants.HashToken(refreshToken),
                SecurityStamp = user.SecurityStamp,
                CreatedAt = now,
                LastUsedAt = now,
            });
            await context.SaveChangesAsync(cancellationToken);

            return Result.Ok(OAuthGrants.Response(tokens, user, refreshToken, now));
        }
        catch (Exception ex)
        {
            return Result.Error<OAuthTokenResponse>(ResultErrors.FromException(ex, $"Could not link the account. {ex.Message}"));
        }
    }
}
