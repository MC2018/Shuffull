using Shuffull.Core.Authentication;
using Shuffull.Core.Models.Database;

namespace Shuffull.Api.Tools.Authorization;

/// <summary>
/// Host-side implementation of <see cref="IAuthTokenGenerator"/>. Wraps the existing
/// <see cref="JwtHelper"/> and owns the token lifetime policy (30 days, matching the legacy
/// UserController) so Shuffull.Core handlers stay free of JWT infrastructure.
/// </summary>
public class JwtAuthTokenGenerator : IAuthTokenGenerator
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(30);

    /// <summary>A linked skill's access token lives an hour; it refreshes with its refresh token.</summary>
    public static readonly TimeSpan PlayTokenLifetime = TimeSpan.FromHours(1);

    private readonly JwtHelper _jwtHelper;

    public JwtAuthTokenGenerator(JwtHelper jwtHelper)
    {
        _jwtHelper = jwtHelper;
    }

    public AuthToken Generate(User user)
    {
        var expiration = DateTime.UtcNow.Add(TokenLifetime);
        var token = _jwtHelper.GenerateJwtToken(user, expiration);
        return new AuthToken(token, expiration);
    }

    public AuthToken GeneratePlay(User user, DateTime issuedAt)
    {
        var expiration = issuedAt + PlayTokenLifetime;
        return new AuthToken(_jwtHelper.GenerateJwtToken(user, issuedAt, expiration, JwtHelper.PlayScope), expiration);
    }
}
