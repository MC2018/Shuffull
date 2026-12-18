using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.OAuth.RefreshOAuthGrant;

/// <summary>
/// A fresh access token for a refresh token. The refresh token itself doesn't rotate: Alexa keeps using the one it
/// has, so a lost response can't strand the link.
/// </summary>
public record RefreshOAuthGrantCommand(string RefreshToken, string ClientId) : IRequest<Result<OAuthTokenResponse>>;
