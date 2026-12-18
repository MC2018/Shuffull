using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using FluentValidation;
using Nut.Results;
using Shuffull.Api.Services.OAuth;
using Shuffull.Core.Authentication;
using Shuffull.Core.Behaviors;
using Shuffull.Core.Features.OAuth;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Features.Users;
using Shuffull.Core.Features.Users.AuthenticateUser;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Persistence;
using Shuffull.Core.Tests.Infrastructure;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Api;

/// <summary>
/// Account linking for the Alexa skill (Shuffull#157) end to end through the real controller: the sign-in page, the
/// code, the token swap and refresh. The password check itself is the login handler's and is stubbed here; what's
/// pinned is that the page hashes exactly as the app does.
/// </summary>
public class OAuthEndpointsTest : IDisposable
{
    private const string Redirect = "https://pitangui.amazon.com/api/skill/link/TEST";
    private const string Verifier = "a-pkce-verifier-that-is-long-enough-for-the-spec-0123456789";

    private readonly DatabaseFixture _database = new();
    private readonly ManualTimeProvider _clock = new(new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc));
    private readonly OAuthCodeStore _codes;
    private readonly User _alice = new() { UserId = "user-1", Username = "alice", Version = DateTime.UtcNow, ServerHash = "hash", SecurityStamp = "stamp-1" };

    public OAuthEndpointsTest()
    {
        _codes = new OAuthCodeStore(_clock);
        _database.Context.Users.Add(_alice);
        _database.Context.SaveChanges();
    }

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private static string Challenge(string verifier) => WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>The password check, stubbed: only alice with "pass word", hashed the way the app hashes it.</summary>
    private sealed class StubAuthenticateUser : IRequestHandler<AuthenticateUserCommand, Result<AuthSessionResponse>>
    {
        public Task<Result<AuthSessionResponse>> Handle(AuthenticateUserCommand request, CancellationToken cancellationToken) =>
            Task.FromResult(request is { Username: "alice" } && request.UserHash == Hasher.Argon2Hash("alice;pass word")
                ? Result.Ok(new AuthSessionResponse(new UserDto("user-1", "alice", DateTime.UtcNow, false), "app-token", DateTime.UtcNow))
                : Result.Error<AuthSessionResponse>("Username/password is incorrect."));
    }

    private Task<ApiTestHost> StartAsync()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = "test-secret-key-that-is-long-enough-123456",
            ["OAuth:Clients:0:ClientId"] = "alexa",
            ["OAuth:Clients:0:ClientSecret"] = "alexa-secret",
            ["OAuth:Clients:0:Name"] = "Custom <Shuffler>",
            ["OAuth:Clients:0:RedirectUris:0"] = Redirect,
            ["OAuth:Clients:1:ClientId"] = "other",
            ["OAuth:Clients:1:ClientSecret"] = "other-secret",
            ["OAuth:Clients:1:RedirectUris:0"] = "https://other.test/cb",
            // Half-configured: no secret, so it must not exist at all.
            ["OAuth:Clients:2:ClientId"] = "no-secret",
            ["OAuth:Clients:2:RedirectUris:0"] = "https://other.test/cb",
        }).Build();

        return ApiTestHost.StartAsync(services =>
        {
            var coreAssembly = typeof(ValidationBehavior<,>).Assembly;
            services.AddSingleton<IConfiguration>(configuration);
            services.AddSingleton<TimeProvider>(_clock);
            services.AddSingleton(_codes);
            services.AddScoped<ShuffullContext>(_ => _database.CreateContext());
            services.AddScoped<JwtHelper>();
            services.AddScoped<IAuthTokenGenerator, JwtAuthTokenGenerator>();
            services.AddValidatorsFromAssemblies([coreAssembly]);
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssemblies(coreAssembly);
                cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            });
            // Registered after the scan, so it replaces the real login handler.
            services.AddTransient<IRequestHandler<AuthenticateUserCommand, Result<AuthSessionResponse>>, StubAuthenticateUser>();
        });
    }

    private static string AuthorizeUrl(string clientId = "alexa", string redirect = Redirect, string? challenge = null, string? method = null)
    {
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirect, ["state"] = "s<t>&ate",
        };
        if (challenge is not null)
        {
            query["code_challenge"] = challenge;
        }
        if (method is not null)
        {
            query["code_challenge_method"] = method;
        }
        return QueryHelpers.AddQueryString("/oauth/authorize", query);
    }

    private static Task<HttpResponseMessage> SignInAsync(ApiTestHost host, string password, string? challenge = null) =>
        host.Client.PostAsync("/oauth/authorize", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = "alexa", ["redirect_uri"] = Redirect, ["state"] = "s<t>&ate",
            ["code_challenge"] = challenge ?? Challenge(Verifier), ["code_challenge_method"] = "S256",
            ["username"] = "alice", ["password"] = password,
        }));

    private static Task<HttpResponseMessage> TokenAsync(ApiTestHost host, Dictionary<string, string> form, string clientId = "alexa", string secret = "alexa-secret")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        return host.Client.SendAsync(request);
    }

    private static async Task<string> CodeFromSignInAsync(ApiTestHost host)
    {
        var response = await SignInAsync(host, "pass word");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        Assert.StartsWith(Redirect + "?", location);
        var query = QueryHelpers.ParseQuery(new Uri(location).Query);
        Assert.Equal("s<t>&ate", query["state"]);
        return query["code"]!;
    }

    private static Task<HttpResponseMessage> SwapCodeAsync(ApiTestHost host, string code, string verifier = Verifier) =>
        TokenAsync(host, new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect, ["code_verifier"] = verifier });

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    [Theory]
    [InlineData("unknown", Redirect)]
    [InlineData("no-secret", "https://other.test/cb")]
    [InlineData("alexa", "https://evil.test/cb")]
    [InlineData("alexa", Redirect + "/extra")]
    public async Task AnUnknownClientOrRedirect_GetsAnErrorPage_NeverARedirect(string clientId, string redirect)
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(AuthorizeUrl(clientId, redirect));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task TheSignInPage_CarriesTheRequest_Encoded_AndCanNotBeFramed()
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(AuthorizeUrl(challenge: Challenge(Verifier), method: "S256"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("name=\"state\" value=\"s&lt;t&gt;&amp;ate\"", html);
        Assert.Contains("Link Custom &lt;Shuffler&gt; to Shuffull", html);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Theory]
    [InlineData("plain")]
    [InlineData(null)]
    public async Task OnlyS256Pkce_IsAccepted(string? method)
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(AuthorizeUrl(challenge: "abc", method: method));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("error=invalid_request", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task AWrongPassword_ShowsTheFormAgain_WithNoCode()
    {
        await using var host = await StartAsync();

        var response = await SignInAsync(host, "wrong");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("didn&#39;t match", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SignIn_ThenSwapTheCode_GivesAJwtForTheUser_AndARefreshTokenThatWorks()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);

        var response = await SwapCodeAsync(host, code);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var body = await JsonAsync(response);
        Assert.Equal("bearer", body["token_type"]!.GetValue<string>());
        Assert.Equal(3600, body["expires_in"]!.GetValue<int>());
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(body["access_token"]!.GetValue<string>());
        Assert.Equal("user-1", jwt.Claims.Single(c => c.Type == JwtHelper.UserIdClaim).Value);
        Assert.Equal(_clock.UtcNow, jwt.ValidFrom); // one clock for not-before and expiry, so a test clock works
        Assert.Equal(_clock.UtcNow.AddHours(1), jwt.ValidTo);
        Assert.Equal(JwtHelper.PlayScope, jwt.Claims.Single(c => c.Type == JwtHelper.ScopeClaim).Value);

        var refreshToken = body["refresh_token"]!.GetValue<string>();
        var grant = await _database.CreateContext().OAuthGrants.SingleAsync();
        Assert.Equal(OAuthGrants.HashToken(refreshToken), grant.RefreshTokenHash);
        Assert.NotEqual(refreshToken, grant.RefreshTokenHash);

        _clock.UtcNow = _clock.UtcNow.AddDays(30);
        var refreshed = await TokenAsync(host, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken });
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var refreshedBody = await JsonAsync(refreshed);
        Assert.Equal(refreshToken, refreshedBody["refresh_token"]!.GetValue<string>());
        Assert.Equal(_clock.UtcNow, (await _database.CreateContext().OAuthGrants.SingleAsync()).LastUsedAt);
    }

    [Fact]
    public async Task ClientCredentialsInTheBody_AreAcceptedToo()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);

        var response = await host.Client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect, ["code_verifier"] = Verifier,
            ["client_id"] = "alexa", ["client_secret"] = "alexa-secret",
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ACode_WorksOnce()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);

        Assert.Equal(HttpStatusCode.OK, (await SwapCodeAsync(host, code)).StatusCode);
        var again = await SwapCodeAsync(host, code);

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(again))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task AWrongPkceVerifier_SpendsTheCode()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);

        Assert.Equal(HttpStatusCode.BadRequest, (await SwapCodeAsync(host, code, verifier: "not-the-verifier")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SwapCodeAsync(host, code)).StatusCode);
    }

    [Fact]
    public async Task ACode_ExpiresAfterFiveMinutes()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);

        _clock.UtcNow += OAuthCodeStore.Lifetime;

        Assert.Equal(HttpStatusCode.BadRequest, (await SwapCodeAsync(host, code)).StatusCode);
    }

    [Fact]
    public async Task AWrongSecret_IsInvalidClient()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);

        var response = await TokenAsync(host,
            new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect, ["code_verifier"] = Verifier },
            secret: "wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid_client", (await JsonAsync(response))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnotherClient_CanNotSwapTheCode_OrUseTheRefreshToken()
    {
        await using var host = await StartAsync();
        var code = await CodeFromSignInAsync(host);
        var stolen = await TokenAsync(host,
            new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect, ["code_verifier"] = Verifier },
            clientId: "other", secret: "other-secret");
        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);

        var refreshToken = (await JsonAsync(await SwapCodeAsync(host, await CodeFromSignInAsync(host))))["refresh_token"]!.GetValue<string>();
        var response = await TokenAsync(host, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken },
            clientId: "other", secret: "other-secret");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task APasswordChange_EndsTheLink()
    {
        await using var host = await StartAsync();
        var refreshToken = (await JsonAsync(await SwapCodeAsync(host, await CodeFromSignInAsync(host))))["refresh_token"]!.GetValue<string>();

        _alice.SecurityStamp = "stamp-2";
        await _database.Context.SaveChangesAsync();
        var response = await TokenAsync(host, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(response))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task ALinkUnusedForTheIdleLifetime_Dies_AndItsGrantIsDeleted()
    {
        await using var host = await StartAsync();
        var refreshToken = (await JsonAsync(await SwapCodeAsync(host, await CodeFromSignInAsync(host))))["refresh_token"]!.GetValue<string>();
        var refresh = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken };

        _clock.UtcNow += OAuthGrants.IdleLifetime; // exactly at the limit: still alive, and the clock restarts
        Assert.Equal(HttpStatusCode.OK, (await TokenAsync(host, refresh)).StatusCode);
        _clock.UtcNow += OAuthGrants.IdleLifetime + TimeSpan.FromSeconds(1);
        var response = await TokenAsync(host, refresh);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(response))["error"]!.GetValue<string>());
        Assert.Empty(await _database.CreateContext().OAuthGrants.ToListAsync());
    }

    [Fact]
    public async Task AnUnknownGrantType_IsUnsupported()
    {
        await using var host = await StartAsync();

        var response = await TokenAsync(host, new() { ["grant_type"] = "password", ["username"] = "alice", ["password"] = "pass word" });

        Assert.Equal("unsupported_grant_type", (await JsonAsync(response))["error"]!.GetValue<string>());
    }
}
