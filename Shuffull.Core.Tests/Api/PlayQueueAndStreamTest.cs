using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shuffull.Api.Services;
using Shuffull.Core.Behaviors;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Persistence;
using Shuffull.Core.Persistence.Repositories;
using Shuffull.Core.Services;
using Shuffull.Core.Tests.Infrastructure;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Api;

/// <summary>
/// What the Alexa skill plays (Shuffull#157). <c>/api/v1/play-queue</c> picks each song by the app's shuffle rules from
/// a playlist, a Genre Jam, the library or one song, counts the pick as a play, and signs a link to it;
/// <c>GET /api/v1/stream/{songId}</c> serves exactly what a valid link names, with ranges, and nothing to anyone else.
/// The pool rules themselves are pinned in <see cref="Features.PlayQueue.ShufflePoolTest"/>.
/// </summary>
public class PlayQueueAndStreamTest : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseFixture _database = new();
    private readonly SongMediaFolders _media = new();
    private readonly ManualTimeProvider _clock = new(T0);
    private readonly ScriptedShuffleRandom _random = new();
    private readonly User _alice = new() { UserId = "alice", Username = "alice", Version = T0, ServerHash = "hash" };
    private readonly User _bob = new() { UserId = "bob", Username = "bob", Version = T0, ServerHash = "hash" };

    public PlayQueueAndStreamTest()
    {
        var context = _database.Context;
        context.Users.AddRange(_alice, _bob);
        context.Artists.Add(new Artist { ArtistId = "artist-1", Name = "Bing" });
        foreach (var id in new[] { "liked", "plain", "disliked", "fresh", "bobs" })
        {
            context.Songs.Add(new Song { SongId = id, Name = $"Song {id}", FileHash = $"hash-{id}", FileExtension = ".mp3", Version = T0 });
            _media.WriteAudio($"hash-{id}", ".mp3", 1000);
        }
        _media.WriteArt("hash-liked", 10);
        context.SongArtists.Add(new SongArtist { SongId = "liked", ArtistId = "artist-1" });
        context.SongArtists.Add(new SongArtist { SongId = "bobs", ArtistId = "artist-1" });
        AddUserSong("alice", "liked", LikeStatus.Like, T0.AddDays(-3));
        AddUserSong("alice", "plain", LikeStatus.Neutral, T0.AddDays(-2));
        AddUserSong("alice", "disliked", LikeStatus.Dislike, DateTime.MinValue);
        AddUserSong("bob", "bobs", LikeStatus.Neutral, T0.AddDays(-1));
        context.Playlists.Add(new Playlist { PlaylistId = "xmas", UserId = "alice", Name = "Classic Christmas Jam", Version = T0 });
        context.Playlists.Add(new Playlist { PlaylistId = "bobs-list", UserId = "bob", Name = "Bob's", Version = T0 });
        foreach (var songId in new[] { "liked", "plain", "disliked", "fresh" })
        {
            context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = $"xmas-{songId}", PlaylistId = "xmas", SongId = songId });
        }
        context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = "bobs-1", PlaylistId = "bobs-list", SongId = "bobs" });
        // The app stores the artist filter by its own id for "Bing", not the server's "artist-1".
        context.GenreJams.Add(new GenreJam
        {
            GenreJamId = "bing-jam", UserId = "alice", Name = "Bing Jam", Version = T0,
            Whitelists = GenreJamFilters.Empty with { ArtistIds = [AppArtistIds.For("Bing")] }, Blacklists = GenreJamFilters.Empty,
        });
        context.GenreJams.Add(new GenreJam
        {
            GenreJamId = "bobs-jam", UserId = "bob", Name = "Bob's Jam", Version = T0,
            Whitelists = GenreJamFilters.Empty, Blacklists = GenreJamFilters.Empty,
        });
        context.SaveChanges();
    }

    private void AddUserSong(string userId, string songId, LikeStatus likeStatus, DateTime lastPlayed) =>
        _database.Context.UserSongs.Add(new UserSong { UserId = userId, SongId = songId, LikeStatus = likeStatus, LastPlayed = lastPlayed, Version = T0 });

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
        services.AddSingleton<IShuffleRandom>(_random);
        services.AddSingleton<StreamLinks>();
        services.AddSingleton<IStreamLinks>(sp => sp.GetRequiredService<StreamLinks>());
        services.AddSingleton(_media.Store);
        services.AddSingleton<ISongMediaSizes>(_media.Store);
        services.AddScoped<ShuffullContext>(_ => _database.CreateContext());
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<ShuffullContext>());
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddValidatorsFromAssemblies([coreAssembly]);
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblies(coreAssembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
    }, signedInAs);

    /// <summary>Asks for the next song, a minute after the last ask, so each pick's stamp is later than the one before.</summary>
    private async Task<JsonNode> NextAsync(ApiTestHost host, string source, string? afterSongId)
    {
        _clock.UtcNow = _clock.UtcNow.AddMinutes(1);
        var response = await host.Client.PostAsJsonAsync("api/v1/play-queue/next", new { source, afterSongId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private async Task<List<string>> PlayAsync(ApiTestHost host, string source, int count)
    {
        var played = new List<string>();
        string? current = null;
        for (var i = 0; i < count; i++)
        {
            current = (await NextAsync(host, source, current))["songId"]!.GetValue<string>();
            played.Add(current);
        }
        return played;
    }

    private DateTime? LastPlayed(string userId, string songId)
    {
        using var context = _database.CreateContext();
        return context.UserSongs.Where(us => us.UserId == userId && us.SongId == songId).Select(us => (DateTime?)us.LastPlayed).FirstOrDefault();
    }

    [Fact]
    public async Task APlaylistQueue_PlaysNeverPlayedFirst_ThenTheLeastRecentlyPlayed_AndNeverTheDislike()
    {
        await using var host = await StartAsync(_alice);

        // "fresh" has never played; then the oldest play is the whole window (30% of three songs rounds to none).
        var played = await PlayAsync(host, "playlist:xmas", 5);

        Assert.Equal(["fresh", "liked", "plain", "fresh", "liked"], played);
    }

    [Fact]
    public async Task APick_IsAPlay_ThatSyncsToTheApp()
    {
        await using var host = await StartAsync(_alice);

        var item = await NextAsync(host, "playlist:xmas", null);

        Assert.Equal("fresh", item["songId"]!.GetValue<string>());
        Assert.Equal("playlist:xmas", item["source"]!.GetValue<string>());
        Assert.Equal("Classic Christmas Jam", item["sourceName"]!.GetValue<string>());
        // A first play creates the play record, as it does from the app.
        Assert.Equal(_clock.UtcNow, LastPlayed("alice", "fresh"));
        await using var context = _database.CreateContext();
        Assert.Equal(0, context.Listens.Count());
    }

    [Fact]
    public async Task APlaylistItem_HasNameArtistsArtAndAnHttpsLink()
    {
        await using var host = await StartAsync(_alice);
        AddUserSong("alice", "fresh", LikeStatus.Neutral, T0.AddDays(-1));
        await _database.Context.SaveChangesAsync();

        var item = await NextAsync(host, "playlist:xmas", null);

        Assert.Equal("liked", item["songId"]!.GetValue<string>());
        Assert.Equal("Bing", item["artists"]![0]!.GetValue<string>());
        Assert.Equal("https://shuffull-api.clausius.app/albumart/hash-liked.jpg", item["albumArtUrl"]!.GetValue<string>());
        Assert.StartsWith("https://shuffull-api.clausius.app/api/v1/stream/liked?exp=", item["streamUrl"]!.GetValue<string>());
    }

    [Fact]
    public async Task AJamQueue_MatchesTheAppsArtistIds_ToTheServersArtists()
    {
        await using var host = await StartAsync(_alice);

        var played = await PlayAsync(host, "jam:bing-jam", 3);

        // Both of Bing's songs, never-played "bobs" first; nothing by anyone else.
        Assert.Equal(["bobs", "liked", "bobs"], played);
        var item = await NextAsync(host, "jam:bing-jam", "bobs");
        Assert.Equal("Bing Jam", item["sourceName"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnOnlyTheseLanguagesJam_NeverPlaysASongThatIsAlsoInAnotherLanguage()
    {
        // Shuffull#160: the speaker follows the jam's "Only these" switch, as the app does.
        var context = _database.Context;
        context.Tags.AddRange(new Language { TagId = "en", Name = "English" }, new Language { TagId = "ja", Name = "Japanese" });
        foreach (var (songId, tagId) in new[] { ("liked", "en"), ("fresh", "en"), ("plain", "en"), ("plain", "ja") })
        {
            context.SongTags.Add(new SongTag { SongTagId = $"{songId}-{tagId}", SongId = songId, TagId = tagId });
        }
        context.GenreJams.Add(new GenreJam
        {
            GenreJamId = "english-only", UserId = "alice", Name = "English only", Version = T0, LanguagesOnly = true,
            Whitelists = GenreJamFilters.Empty with { LanguageIds = ["en"] }, Blacklists = GenreJamFilters.Empty,
        });
        context.SaveChanges();
        await using var host = await StartAsync(_alice);

        var played = await PlayAsync(host, "jam:english-only", 6);

        Assert.Equal(["fresh", "liked"], played.Distinct().Order());
    }

    [Fact]
    public async Task TheLibraryQueue_IsRandom_AvoidsTheSongPlayingNow_AndNeverPlaysADislike()
    {
        await using var host = await StartAsync(_alice);

        // Library order is by id: bobs, fresh, liked, plain. 0.3 lands on "fresh"; asked again after "fresh", it
        // re-rolls, and 0.6 lands on "liked".
        _random.Script(0.3, 0.3, 0.6);
        Assert.Equal("fresh", (await NextAsync(host, "library", null))["songId"]!.GetValue<string>());
        Assert.Equal("liked", (await NextAsync(host, "library", "fresh"))["songId"]!.GetValue<string>());

        _random.Script();
        var played = await PlayAsync(host, "library", 40);
        Assert.Equal(["bobs", "fresh", "liked", "plain"], played.Distinct().Order());
    }

    [Fact]
    public async Task ASongQueue_OpensWithThatSong_ThenShufflesTheLibrary()
    {
        await using var host = await StartAsync(_alice);

        var first = await NextAsync(host, "song:plain", null);
        _random.Script(0.0);
        var second = await NextAsync(host, "song:plain", "plain");

        Assert.Equal("plain", first["songId"]!.GetValue<string>());
        Assert.Null(first["sourceName"]);
        Assert.Equal("bobs", second["songId"]!.GetValue<string>());
        Assert.Equal(_clock.UtcNow.AddMinutes(-1), LastPlayed("alice", "plain"));
    }

    [Fact]
    public async Task Previous_WalksBackThroughThePlays_InScope_WithoutCountingAPlay()
    {
        await using var host = await StartAsync(_alice);
        await PlayAsync(host, "playlist:xmas", 3); // fresh, liked, plain
        var plainPlayed = LastPlayed("alice", "plain");

        var previous = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/previous?source=playlist:xmas&songId=plain");
        var beforeThat = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/previous?source=playlist:xmas&songId=liked");
        var beforeFirst = await host.Client.GetAsync("api/v1/play-queue/previous?source=playlist:xmas&songId=fresh");

        Assert.Equal("liked", previous!["songId"]!.GetValue<string>());
        Assert.Equal("fresh", beforeThat!["songId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, beforeFirst.StatusCode);
        Assert.Equal(plainPlayed, LastPlayed("alice", "plain"));
    }

    [Fact]
    public async Task ASongOfTheQueue_ComesWithAFreshLink_AndCountsNoPlay()
    {
        await using var host = await StartAsync(_alice);

        var item = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/songs/liked?source=playlist:xmas");

        Assert.Equal("liked", item!["songId"]!.GetValue<string>());
        Assert.StartsWith("https://shuffull-api.clausius.app/api/v1/stream/liked?exp=", item["streamUrl"]!.GetValue<string>());
        Assert.Equal(T0.AddDays(-3), LastPlayed("alice", "liked"));
    }

    [Fact]
    public async Task ASource_IsDescribedWithoutCountingAPlay()
    {
        await using var host = await StartAsync(_alice);

        var playlist = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/source?source=playlist:xmas");
        var jam = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/source?source=jam:bing-jam");
        var song = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/source?source=song:liked");
        var library = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/source?source=library");

        Assert.Equal("Classic Christmas Jam", playlist!["name"]!.GetValue<string>());
        Assert.Null(playlist["albumArtUrl"]);
        Assert.Equal("Bing Jam", jam!["name"]!.GetValue<string>());
        Assert.Equal("Song liked", song!["name"]!.GetValue<string>());
        Assert.Equal("https://shuffull-api.clausius.app/albumart/hash-liked.jpg", song["albumArtUrl"]!.GetValue<string>());
        Assert.Null(library!["name"]);
        Assert.Equal(T0.AddDays(-3), LastPlayed("alice", "liked"));
        Assert.Null(LastPlayed("alice", "fresh"));
    }

    [Fact]
    public async Task TheCatalog_NamesMyPlaylistsJamsAndLibrary_WithMyLikes_AndCountsNoPlay()
    {
        // Shuffull#162: what the skill's catalog sync job uploads to Alexa.
        _database.Context.Playlists.Add(new Playlist
        {
            PlaylistId = "audition-mix", UserId = "alice", Name = "Auditions 12/19", Version = T0, IsExploratory = true,
        });
        _database.Context.Songs.Add(new Song
        {
            SongId = "audition", Name = "Song audition", FileHash = "hash-audition", FileExtension = ".mp3", Version = T0,
            Exploratory = true,
        });
        await _database.Context.SaveChangesAsync();
        await using var host = await StartAsync(_alice);

        var catalog = await host.Client.GetFromJsonAsync<JsonNode>("api/v1/play-queue/catalog");

        Assert.Equal(["audition-mix", "xmas"], Ids(catalog!["playlists"], "playlistId"));
        Assert.True(catalog["playlists"]![0]!["isExploratory"]!.GetValue<bool>());
        Assert.Equal("Classic Christmas Jam", catalog["playlists"]![1]!["name"]!.GetValue<string>());
        Assert.Equal(["bing-jam"], Ids(catalog["genreJams"], "genreJamId"));
        Assert.Equal("Bing Jam", catalog["genreJams"]![0]!["name"]!.GetValue<string>());
        // The library the shuffle plays: every song on the server, less the audition and Alice's dislike.
        Assert.Equal(["bobs", "fresh", "liked", "plain"], Ids(catalog["songs"], "songId"));
        var liked = catalog["songs"]![2]!;
        Assert.Equal("Song liked", liked["name"]!.GetValue<string>());
        Assert.Equal(["Bing"], liked["artists"]!.AsArray().Select(a => a!.GetValue<string>()).ToList());
        Assert.Equal((int)LikeStatus.Like, liked["likeStatus"]!.GetValue<int>());
        // Bob's play record isn't Alice's like.
        Assert.Equal((int)LikeStatus.Neutral, catalog["songs"]![0]!["likeStatus"]!.GetValue<int>());
        Assert.Null(LastPlayed("alice", "fresh"));
    }

    [Fact]
    public async Task TheCatalog_NeedsASignIn()
    {
        await using var anonymous = await StartAsync(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Client.GetAsync("api/v1/play-queue/catalog")).StatusCode);
    }

    private static List<string> Ids(JsonNode? list, string field) =>
        list!.AsArray().Select(item => item![field]!.GetValue<string>()).ToList();

    [Fact]
    public async Task AnEmptySource_IsNotFound()
    {
        await using var host = await StartAsync(_alice);
        _database.Context.Playlists.Add(new Playlist { PlaylistId = "empty", UserId = "alice", Name = "Empty", Version = T0 });
        await _database.Context.SaveChangesAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/play-queue/source?source=playlist:empty")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsJsonAsync("api/v1/play-queue/next", new { source = "playlist:empty" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/play-queue/source?source=jam:bobs-jam")).StatusCode);
    }

    [Theory]
    [InlineData("playlist:bobs-list")]
    [InlineData("playlist:missing")]
    [InlineData("jam:bobs-jam")]
    [InlineData("song:missing")]
    public async Task SomeoneElsesSource_OrAMissingOne_IsNotFound(string source)
    {
        await using var host = await StartAsync(_alice);

        var response = await host.Client.PostAsJsonAsync("api/v1/play-queue/next", new { source });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheQueue_NeedsASignIn_AndAWellFormedSource()
    {
        await using (var anonymous = await StartAsync(null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await anonymous.Client.PostAsJsonAsync("api/v1/play-queue/next", new { source = "library" })).StatusCode);
        }
        await using var host = await StartAsync(_alice);
        foreach (var source in new[] { "", "everything", "playlist:", ":xmas", "album:1" })
        {
            Assert.Equal(HttpStatusCode.BadRequest,
                (await host.Client.PostAsJsonAsync("api/v1/play-queue/next", new { source })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("api/v1/play-queue/previous?source=library")).StatusCode);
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
