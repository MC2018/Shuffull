using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Shuffull.Api.Services.OAuth;

/// <summary>
/// The short-lived authorization codes between the sign-in page and <c>/oauth/token</c>. Kept in memory: a code lives
/// five minutes and is used once, seconds after it's made, so a restart in between only means the user taps "link"
/// again. This assumes one API instance, as the playback hub already does.
/// </summary>
public class OAuthCodeStore(TimeProvider timeProvider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, PendingCode> _codes = new(StringComparer.Ordinal);

    private sealed record PendingCode(string UserId, string ClientId, string RedirectUri, string? CodeChallenge, DateTimeOffset ExpiresAt);

    /// <param name="codeChallenge">The PKCE S256 challenge, if the client sent one; the token request must then prove it.</param>
    public string Issue(string userId, string clientId, string redirectUri, string? codeChallenge)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (key, pending) in _codes)
        {
            if (pending.ExpiresAt <= now)
            {
                _codes.TryRemove(key, out _);
            }
        }

        var code = Base64Url(RandomNumberGenerator.GetBytes(32));
        _codes[code] = new PendingCode(userId, clientId, redirectUri, codeChallenge, now + Lifetime);
        return code;
    }

    /// <summary>
    /// The user the code was issued to, or null. The code is spent by the first attempt, right or wrong, so a guessed or
    /// stolen code can't be retried with other parameters.
    /// </summary>
    public string? Redeem(string? code, string clientId, string? redirectUri, string? codeVerifier)
    {
        if (string.IsNullOrEmpty(code) || !_codes.TryRemove(code, out var pending))
        {
            return null;
        }

        if (pending.ExpiresAt <= timeProvider.GetUtcNow()
            || !string.Equals(pending.ClientId, clientId, StringComparison.Ordinal)
            || !string.Equals(pending.RedirectUri, redirectUri, StringComparison.Ordinal))
        {
            return null;
        }

        if (pending.CodeChallenge is not null)
        {
            if (string.IsNullOrEmpty(codeVerifier))
            {
                return null;
            }
            var expected = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(pending.CodeChallenge)))
            {
                return null;
            }
        }

        return pending.UserId;
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
