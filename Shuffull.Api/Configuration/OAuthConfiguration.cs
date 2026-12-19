namespace Shuffull.Api.Configuration;

/// <summary>
/// The apps allowed to link a Shuffull account through <c>/oauth/authorize</c> and <c>/oauth/token</c> (Shuffull#157).
/// Today that is the Alexa skill (client 0) and the skill's catalog sync job (client 1, Shuffull#162). Both get
/// play-scoped tokens. No clients configured means account linking is off: every request is refused as an unknown
/// client.
///
/// <para>Set through env, never in appsettings (this repo is public):
/// <c>OAuth__Clients__N__ClientId</c>, <c>OAuth__Clients__N__ClientSecret</c> and one
/// <c>OAuth__Clients__N__RedirectUris__M</c> per redirect URL the client may use (for the skill, the list the Alexa
/// console shows under account linking).</para>
/// </summary>
public class OAuthConfiguration
{
    public const string Section = "OAuth";

    public List<OAuthClient> Clients { get; set; } = [];

    public static OAuthConfiguration Load(IConfiguration configuration)
    {
        var config = configuration.GetSection(Section).Get<OAuthConfiguration>() ?? new OAuthConfiguration();
        // A half-configured client (an env var missing) must not become one that accepts anything.
        config.Clients = config.Clients
            .Where(c => !string.IsNullOrWhiteSpace(c.ClientId) && !string.IsNullOrWhiteSpace(c.ClientSecret))
            .Select(c => new OAuthClient
            {
                ClientId = c.ClientId,
                ClientSecret = c.ClientSecret,
                Name = c.Name,
                RedirectUris = c.RedirectUris.Where(u => !string.IsNullOrWhiteSpace(u)).ToList(),
            })
            .ToList();
        return config;
    }

    public OAuthClient? Find(string? clientId) =>
        string.IsNullOrEmpty(clientId) ? null : Clients.FirstOrDefault(c => string.Equals(c.ClientId, clientId, StringComparison.Ordinal));
}

public class OAuthClient
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Shown on the sign-in page ("Link Custom Shuffler to your Shuffull account").</summary>
    public string? Name { get; set; }

    /// <summary>Compared exactly, never by prefix: a redirect elsewhere would hand the code to someone else.</summary>
    public List<string> RedirectUris { get; set; } = [];

    public bool AllowsRedirect(string? redirectUri) =>
        !string.IsNullOrEmpty(redirectUri) && RedirectUris.Contains(redirectUri, StringComparer.Ordinal);
}
