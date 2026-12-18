using System.Text.Json.Serialization;

namespace Shuffull.Api.Configuration;

/// <summary>
/// Where the outside world reaches this API (<c>Shuffull:PublicBaseUrl</c>). Configured, not read off the request: the
/// API sits behind Cloudflare with no forwarded-headers setup, so a request looks like plain http to the container,
/// and links handed to speakers must be https.
/// </summary>
public class PublicSiteConfiguration
{
    [JsonIgnore]
    public const string PublicBaseUrlKey = "Shuffull:PublicBaseUrl";

    public const string DefaultPublicBaseUrl = "https://shuffull-api.clausius.app";

    /// <summary>The base URL without a trailing slash.</summary>
    public string PublicBaseUrl { get; init; } = DefaultPublicBaseUrl;

    /// <summary>Reads the key; unset or blank means <see cref="DefaultPublicBaseUrl"/>.</summary>
    public static PublicSiteConfiguration Load(IConfiguration configuration)
    {
        var baseUrl = configuration[PublicBaseUrlKey];
        return new PublicSiteConfiguration
        {
            PublicBaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultPublicBaseUrl : baseUrl).TrimEnd('/'),
        };
    }
}
