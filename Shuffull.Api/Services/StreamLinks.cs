using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Shuffull.Api.Configuration;
using Shuffull.Core.Services;

namespace Shuffull.Api.Services;

/// <summary>
/// Signs and checks the short-lived song links that speakers stream from (<c>GET /api/v1/stream/{songId}</c>,
/// Shuffull#157). An Echo fetches audio by URL with no way to send a bearer token, so the link carries its own
/// proof: an HMAC over the song id and an expiry. A link opens one song for <see cref="Lifetime"/>, nothing else.
///
/// <para>The key is derived from <c>Jwt:Secret</c> under its own label, so there is no new secret to deploy, and a
/// link can never pass as a JWT signature or the other way round. Changing <c>JWT_SECRET</c> voids every open link,
/// which costs at most the song that's playing.</para>
/// </summary>
public class StreamLinks : IStreamLinks
{
    /// <summary>Long enough for any one song plus pause time; Alexa asks for the next link as each song nears its end.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    public const string DefaultPublicBaseUrl = "https://shuffull-api.clausius.app";

    private readonly byte[] _key;
    private readonly string _baseUrl;
    private readonly TimeProvider _timeProvider;

    public StreamLinks(IConfiguration configuration, TimeProvider timeProvider)
    {
        var secret = JwtConfiguration.Load(configuration).Secret;
        _key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes("shuffull/stream-link/v1"));
        // Configured, not read off the request: the API sits behind Cloudflare with no forwarded-headers setup, so
        // the request looks like plain http to the container, and speakers only play https.
        var baseUrl = configuration["Shuffull:PublicBaseUrl"];
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultPublicBaseUrl : baseUrl).TrimEnd('/');
        _timeProvider = timeProvider;
    }

    public StreamLink ForSong(string songId)
    {
        var expiresAt = _timeProvider.GetUtcNow() + Lifetime;
        var exp = expiresAt.ToUnixTimeSeconds();
        var url = $"{_baseUrl}/api/v1/stream/{Uri.EscapeDataString(songId)}?exp={exp}&sig={Sign(songId, exp)}";
        return new StreamLink(url, DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime);
    }

    public string AlbumArtUrl(string fileHash) => $"{_baseUrl}/albumart/{Uri.EscapeDataString(fileHash)}.jpg";

    /// <summary>True while the link is unexpired and its signature is this server's for exactly this song.</summary>
    public bool IsValid(string songId, long exp, string? sig)
    {
        if (string.IsNullOrEmpty(sig) || exp <= _timeProvider.GetUtcNow().ToUnixTimeSeconds())
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(songId, exp)), Encoding.ASCII.GetBytes(sig));
    }

    private string Sign(string songId, long exp)
    {
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{songId}\n{exp.ToString(CultureInfo.InvariantCulture)}"));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
