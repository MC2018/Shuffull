using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shuffull.Api.Services;
using Shuffull.Api.Services.FileStorage;
using Shuffull.Core.Features.Artists.GetPendingArtistImages;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Services;
using Shuffull.Core.Tests.Features.Artists;
using Shuffull.Core.Tests.Infrastructure;
using Shuffull.Core.Tests.Services;
using SkiaSharp;

namespace Shuffull.Core.Tests.Api;

/// <summary>
/// The artist photo endpoints over HTTP, with the real store on a temp folder: the funnel's poll and report
/// (shuffull-workspace#183), and the app's artist sync that carries the photo's hash.
/// </summary>
public sealed class ArtistsEndpointTest : IDisposable
{
    private readonly DatabaseFixture _database = new();
    private readonly RecordingHealthSignals _signals = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"artist-endpoint-{Guid.NewGuid():N}");
    private readonly User _user = new() { UserId = "user-1", Username = "max" };

    public void Dispose()
    {
        _database.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private Task<ApiTestHost> StartAsync(User? signedInAs = null) => ProducerEndpointsHost.StartAsync(_database, _signals, services =>
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Shuffull:Files:AlbumArtDirectory"] = _root })
            .Build();
        services.AddSingleton<IArtistArtStore>(new ArtistArtStore(configuration, new LocalFileStorageService(), NullLogger<ArtistArtStore>.Instance));
    }, signedInAs);

    private async Task SeedAsync()
    {
        _database.Context.AddArtist("artist-1");
        _database.Context.AddSong("song-1", externalId: "video-1", artistIds: ["artist-1"]);
        await _database.Context.SaveChangesAsync();
    }

    private static HttpRequestMessage Report(string details, byte[]? image = null, string artistId = "artist-1")
    {
        var form = new MultipartFormDataContent { { new StringContent(details), "details" } };
        if (image != null)
        {
            var file = new ByteArrayContent(image);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(file, "image", "photo.png");
        }
        var request = ProducerEndpointsHost.Producer(HttpMethod.Put, $"api/v1/artists/{artistId}/image");
        request.Content = form;
        return request;
    }

    private async Task<Artist> ReloadAsync() =>
        await _database.CreateContext().Artists.AsNoTracking().SingleAsync(a => a.ArtistId == "artist-1");

    [Fact]
    public async Task PendingImages_ListsTheArtist_WithItsSongs()
    {
        await SeedAsync();
        await using var host = await StartAsync();

        var response = await host.Client.SendAsync(ProducerEndpointsHost.Producer(HttpMethod.Get, "api/v1/artists/pending-images?limit=10"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            """{"artists":[{"artistId":"artist-1","name":"Artist artist-1","songs":[{"songId":"song-1","name":"Song song-1","externalSongId":"video-1"}]}],"remaining":1}""",
            await response.Content.ReadAsStringAsync());
        Assert.Equal(ProducerEndpointsHost.Now + GetPendingArtistImagesHandler.FirstLease, (await ReloadAsync()).NextImageAttemptAt);
    }

    [Fact]
    public async Task APhoto_IsStored_Served_AndSynced()
    {
        await SeedAsync();
        await using var host = await StartAsync(_user);

        var response = await host.Client.SendAsync(Report("""{"source":"deezer"}""", ArtistArtStoreTest.Photo(SKColors.Red)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var artist = await ReloadAsync();
        Assert.NotNull(artist.ImageHash);
        Assert.Equal(
            $$"""{"artistId":"artist-1","outcome":"stored","imageHash":"{{artist.ImageHash}}","nextAttemptAt":null}""",
            await response.Content.ReadAsStringAsync());
        Assert.True(File.Exists(Path.Combine(_root, "artists", $"{artist.ImageHash}.jpg")));
        Assert.Equal(ProducerEndpointsHost.Now, artist.Version);

        var changed = await host.Client.GetAsync("api/v1/artists/changed?afterDate=2026-01-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        // SQLite reads the Version back without its UTC kind, so no "Z" here; Postgres keeps it.
        Assert.Equal(
            $$"""{"artists":[{"artistId":"artist-1","name":"Artist artist-1","imageHash":"{{artist.ImageHash}}","version":"2026-11-13T12:00:00"}],"endOfList":true}""",
            await changed.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task NoneFound_BacksTheArtistOff()
    {
        await SeedAsync();
        await using var host = await StartAsync();

        var response = await host.Client.SendAsync(Report("""{"source":"deezer,wikipedia","noneFound":true}"""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            """{"artistId":"artist-1","outcome":"noneFound","imageHash":null,"nextAttemptAt":"2026-11-20T12:00:00Z"}""",
            await response.Content.ReadAsStringAsync());
        var artist = await ReloadAsync();
        Assert.Equal(1, artist.ImageAttempts);
        Assert.Equal("deezer,wikipedia", artist.ImageSource);
    }

    [Theory]
    [InlineData("""{"source":"deezer"}""", false)]
    [InlineData("""{"source":"deezer","noneFound":true}""", true)]
    [InlineData("""{"noneFound":true}""", false)]
    [InlineData("not json", false)]
    public async Task ABadReport_Is400_AndChangesNothing(string details, bool withImage)
    {
        await SeedAsync();
        await using var host = await StartAsync();

        var response = await host.Client.SendAsync(Report(details, withImage ? ArtistArtStoreTest.Photo(SKColors.Red) : null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var artist = await ReloadAsync();
        Assert.Null(artist.ImageHash);
        Assert.Equal(0, artist.ImageAttempts);
    }

    [Fact]
    public async Task AnUndecodableImage_Is400()
    {
        await SeedAsync();
        await using var host = await StartAsync();

        var response = await host.Client.SendAsync(Report("""{"source":"deezer"}""", "not an image"u8.ToArray()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("could not be decoded", await response.Content.ReadAsStringAsync());
        Assert.Null((await ReloadAsync()).ImageHash);
    }

    [Fact]
    public async Task AnUnknownArtist_Is404()
    {
        await SeedAsync();
        await using var host = await StartAsync();

        var response = await host.Client.SendAsync(Report("""{"source":"deezer","noneFound":true}""", artistId: "nobody"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Changed_NeedsASignedInUser()
    {
        await SeedAsync();
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync("api/v1/artists/changed?afterDate=2026-01-01T00:00:00Z");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
