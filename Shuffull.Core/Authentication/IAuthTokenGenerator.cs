using Shuffull.Core.Models.Database;

namespace Shuffull.Core.Authentication;

/// <summary>
/// Issues an authentication token for a user. The concrete implementation (JWT signing, secret,
/// lifetime policy) lives in the host (Shuffull.Api) so Shuffull.Core stays free of web/JWT
/// infrastructure; handlers depend only on this abstraction.
/// </summary>
public interface IAuthTokenGenerator
{
    AuthToken Generate(User user);

    /// <summary>
    /// A short-lived token issued at <paramref name="issuedAt"/> that reads the play queue and nothing else, for a
    /// linked speaker skill (Shuffull#157).
    /// </summary>
    AuthToken GeneratePlay(User user, DateTime issuedAt);
}

/// <summary>A signed token plus the instant it expires.</summary>
public record AuthToken(string Token, DateTime Expiration);
