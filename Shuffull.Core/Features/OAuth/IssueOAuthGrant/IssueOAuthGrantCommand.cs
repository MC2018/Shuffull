using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.OAuth.IssueOAuthGrant;

/// <summary>A new link after a completed sign-in: one grant row, and the first access and refresh tokens.</summary>
public record IssueOAuthGrantCommand(string UserId, string ClientId) : IRequest<Result<OAuthTokenResponse>>;
