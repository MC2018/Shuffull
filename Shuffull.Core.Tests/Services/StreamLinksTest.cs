using Microsoft.Extensions.Configuration;
using Shuffull.Api.Services;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Services;

/// <summary>A stream link opens one song until it expires, and nothing else; the URL is the public https host.</summary>
public class StreamLinksTest
{
    private readonly ManualTimeProvider _clock = new(new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc));

    private StreamLinks Create(string secret = "test-secret-key-that-is-long-enough-123456", string? baseUrl = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = secret,
            ["Shuffull:PublicBaseUrl"] = baseUrl,
        }).Build(), _clock);

    private static (string SongId, long Exp, string Sig) Parse(string url)
    {
        var uri = new Uri(url);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
        return (Uri.UnescapeDataString(uri.Segments[^1]), long.Parse(query["exp"]!), query["sig"]!);
    }

    [Fact]
    public void ALink_IsValidForItsSong_UntilItExpires()
    {
        var links = Create();
        var link = links.ForSong("song-1");
        var (songId, exp, sig) = Parse(link.Url);

        Assert.Equal("song-1", songId);
        Assert.Equal(_clock.UtcNow + StreamLinks.Lifetime, link.ExpiresAt);
        Assert.True(links.IsValid(songId, exp, sig));

        _clock.UtcNow += StreamLinks.Lifetime;
        Assert.False(links.IsValid(songId, exp, sig));
    }

    [Fact]
    public void ALink_DoesNotOpenAnotherSong_OrALaterExpiry()
    {
        var links = Create();
        var (_, exp, sig) = Parse(links.ForSong("song-1").Url);

        Assert.False(links.IsValid("song-2", exp, sig));
        Assert.False(links.IsValid("song-1", exp + 3600, sig));
        Assert.False(links.IsValid("song-1", exp, null));
        Assert.False(links.IsValid("song-1", exp, sig[..^1] + (sig[^1] == 'A' ? 'B' : 'A')));
    }

    [Fact]
    public void AnotherServersSecret_DoesNotSignValidLinks()
    {
        var (songId, exp, sig) = Parse(Create(secret: "another-secret-key-that-is-long-enough-99").ForSong("song-1").Url);

        Assert.False(Create().IsValid(songId, exp, sig));
    }

    [Fact]
    public void Urls_UseThePublicHttpsHost()
    {
        Assert.StartsWith("https://shuffull-api.clausius.app/api/v1/stream/song-1?exp=", Create().ForSong("song-1").Url);
        Assert.StartsWith("https://example.test/api/v1/stream/", Create(baseUrl: "https://example.test/").ForSong("x").Url);
        Assert.Equal("https://shuffull-api.clausius.app/albumart/abc.jpg", Create().AlbumArtUrl("abc"));
    }
}
