using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shuffull.Api.Services;
using Shuffull.Core.Behaviors;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Api;

/// <summary>
/// What the Alexa skill plays (Shuffull#157): <c>GET /api/v1/play-queue/item</c> hands out the caller's own songs
/// only, minus dislikes, each with a signed link; <c>GET /api/v1/stream/{songId}</c> serves exactly what a valid link
/// names, with ranges, and nothing to anyone else.
/// </summary>
public class PlayQueueAndStreamTest : IDisposable
{
    private readonly DatabaseFixture _database = new();
    private readonly SongMediaFolders _media = new();
    private readonly ManualTimeProvider _clock = new(new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc));
    private readonly User _alice = new() { UserId = "alice", Username = "alice", Version = DateTime.UtcNow, ServerHash = "hash" };
    private readonly User _bob = new() { UserId = "bob", Username = "bob", Version = DateTime.UtcNow, ServerHash = "hash" };

    public PlayQueueAndStreamTest()
    {
        var context = _database.Context;
        context.Users.AddRange(_alice, _bob);
        context.Artists.Add(new Artist { ArtistId = "artist-1", Name = "Bing" });
        foreach (var id in new[] { "liked", "plain", "disliked", "bobs" })
        {
            context.Songs.Add(new Song { SongId = id, Name = $"Song {id}", FileHash = $"hash-{id}", FileExtension = ".mp3", Version = DateTime.UtcNow });
            _media.WriteAudio($"hash-{id}", ".mp3", 1000);
        }
        _media.WriteArt("hash-liked", 10);
        context.SongArtists.Add(new SongArtist { SongId = "liked", ArtistId = "artist-1" });
        AddUserSong("alice", "liked", LikeStatus.Like);
        AddUserSong("alice", "plain", LikeStatus.Neutral);
        AddUserSong("alice", "disliked", LikeStatus.Dislike);
        AddUserSong("bob", "bobs", LikeStatus.Neutral);
        context.Playlists.Add(new Playlist { PlaylistId = "xmas", UserId = "alice", Name = "Classic Christmas Jam", Version = DateTime.UtcNow });
        context.Playlists.Add(new Playlist { PlaylistId = "bobs-list", UserId = "bob", Name = "Bob's", Version = DateTime.UtcNow });
        foreach (var songId in new[] { "liked", "disliked" })
        {
            context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = $"xmas-{songId}", PlaylistId = "xmas", SongId = songId });
        }
        context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = "bobs-1", PlaylistId = "bobs-list", SongId = "bobs" });
        context.SaveChanges();
    }

    private void AddUserSong(string userId, string songId, LikeStatus likeStatus) =>
        _database.Context.UserSongs.Add(new UserSong { UserId = userId, SongId = songId, LikeStatus = likeStatus, LastPlayed = DateTime.UtcNow, Version = DateTime.UtcNow });

    public void Dispose()
    {
        _database.Dispose();
        _media.Dispose();
        GC.SuppressFinalize(this);
    }

    private Task<ApiTestHost> StartAsync(User? signedInAs) => ApiTestHost.StartAsync(services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = "test-secret-key-that-is-long-enough-123456",
            ["Shuffull:Files:MusicRootDirectory"] = _media.MusicRoot,
            ["Shuffull:Files:AlbumArtDirectory"] = _media.AlbumArt,
        }).Build();
        var coreAssembly = typeof(ValidationBehavior<,>).Assembly;
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<StreamLinks>();
        services.AddSingleton<IStreamLinks>(sp => sp.GetRequiredService<StreamLinks>());
        services.AddSingleton(_media.Store);
        services.AddSingleton<ISongMediaSizes>(_media.Store);
        services.AddScoped<ShuffullContext>(_ => _database.CreateContext());
        services.AddValidatorsFromAssemblies([coreAssembly]);
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblies(coreAssembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
    }, signedInAs);

    private static async Task<List<JsonNode>> ItemsAsync(ApiTestHost host, string query, int count)
    {
        var items = new List<JsonNode>();
        for (var position = 0; position < count; position++)
        {
            var response = await host.Client.GetAsync($"api/v1/play-queue/item?seed=7&position={position}{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            items.Add(JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
        }
        return items;
    }

    [Fact]
    public async Task TheLibraryQueue_PlaysTheCallersSongs_ButNotTheirDislikes()
    {
        await using var host = await StartAsync(_alice);

        var items = await ItemsAsync(host, "", 6);

        Assert.Equal(["liked", "plain"], items.Select(i => i["songId"]!.GetValue<string>()).Distinct().Order());
        Assert.All(items, i => Assert.Equal(2, i["count"]!.GetValue<int>()));
        Assert.All(items, i => Assert.Null(i["playlistId"]));
    }

    [Fact]
    public async Task APlaylistQueue_PlaysThatPlaylist_WithNameArtistsArtAndAnHttpsLink()
    {
        await using var host = await StartAsync(_alice);

        var item = (await ItemsAsync(host, "&playlistId=xmas", 1)).Single();

        Assert.Equal("liked", item["songId"]!.GetValue<string>());
        Assert.Equal("Classic Christmas Jam", item["sourceName"]!.GetValue<string>());
        Assert.Equal(1, item["count"]!.GetValue<int>());
        Assert.Equal("Bing", item["artists"]![0]!.GetValue<string>());
        Assert.Equal("https://shuffull-api.clausius.app/albumart/hash-liked.jpg", item["albumArtUrl"]!.GetValue<string>());
        Assert.StartsWith("https://shuffull-api.clausius.app/api/v1/stream/liked?exp=", item["streamUrl"]!.GetValue<string>());
    }

    [Fact]
    public async Task SomeoneElsesPlaylist_IsNotFound()
    {
        await using var host = await StartAsync(_alice);

        var response = await host.Client.GetAsync("api/v1/play-queue/item?playlistId=bobs-list&seed=1&position=0");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheQueue_NeedsASignIn_AndANonNegativePosition()
    {
        await using (var anonymous = await StartAsync(null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Client.GetAsync("api/v1/play-queue/item?seed=1&position=0")).StatusCode);
        }
        await using var host = await StartAsync(_alice);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("api/v1/play-queue/item?seed=1&position=-1")).StatusCode);
    }

    [Fact]
    public async Task AStreamLink_ServesItsSong_WithRanges_AndNoCaching()
    {
        await using var host = await StartAsync(null);
        var url = new Uri(host.Services.GetRequiredService<StreamLinks>().ForSong("liked").Url);

        var request = new HttpRequestMessage(HttpMethod.Get, url.PathAndQuery);
        request.Headers.Range = new RangeHeaderValue(100, 199);
        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(100, (await response.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal("audio/mpeg", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task AStreamLink_ForOneSong_DoesNotOpenAnother_AndExpires()
    {
        await using var host = await StartAsync(null);
        var url = new Uri(host.Services.GetRequiredService<StreamLinks>().ForSong("liked").Url);

        var otherSong = await host.Client.GetAsync(url.PathAndQuery.Replace("/liked?", "/bobs?"));
        Assert.Equal(HttpStatusCode.Forbidden, otherSong.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync("api/v1/stream/liked")).StatusCode);

        _clock.UtcNow += StreamLinks.Lifetime;
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(url.PathAndQuery)).StatusCode);
    }

    [Fact]
    public async Task AValidLink_ToASongThatIsGone_IsNotFound()
    {
        await using var host = await StartAsync(null);
        var url = new Uri(host.Services.GetRequiredService<StreamLinks>().ForSong("deleted-song").Url);

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(url.PathAndQuery)).StatusCode);
    }
}
