using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Features.Artists.GetArtistsChanged;
using Shuffull.Core.Features.Artists.GetPendingArtistImages;
using Shuffull.Core.Features.Artists.SetArtistImage;
using Shuffull.Core.Services;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Features.Artists;

/// <summary>
/// The artist photo queue and feed against real Postgres, on the real migrations. SQLite can't show how the ordering
/// (a count per artist), the nested song list, the lease (a bulk UPDATE) and the feed's keyset compare translate for
/// Npgsql, which is what prod runs. Skipped unless SHUFFULL_TEST_POSTGRES is set.
/// </summary>
public class ArtistImagesPostgresTest : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private PostgresDatabase? _database;

    private PostgresDatabase Database => _database ?? throw new InvalidOperationException("Postgres is not configured.");

    public async Task InitializeAsync()
    {
        if (PostgresFactAttribute.BaseConnectionString is { Length: > 0 } baseConnectionString)
        {
            _database = await PostgresDatabase.CreateAsync(baseConnectionString);
        }
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    private sealed class FixedStore : IArtistArtStore
    {
        public Task<Result<string>> SaveAsync(byte[] imageBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Ok("photo-hash"));
    }

    [PostgresFact]
    public async Task PendingImages_OrderSongsAndLease_TranslateForPostgres()
    {
        await using (var seed = Database.CreateContext())
        {
            seed.AddArtist("b-one-song");
            seed.AddArtist("a-two-songs");
            seed.AddArtist("c-backing-off", attempts: 1, nextAttempt: Now.AddDays(3));
            seed.AddArtist("d-audition-only");
            seed.AddSong("s1", externalId: "video-1", artistIds: ["b-one-song", "a-two-songs", "c-backing-off"]);
            seed.AddSong("s2", artistIds: ["a-two-songs"]);
            seed.AddSong("s3", exploratory: true, artistIds: ["d-audition-only", "a-two-songs"]);
            await seed.SaveChangesAsync();
        }

        PendingArtistImagesResponse response;
        await using (var context = Database.CreateContext())
        {
            response = (await new GetPendingArtistImagesHandler(context, new ManualTimeProvider(Now))
                .Handle(new GetPendingArtistImagesQuery(10), CancellationToken.None)).Get();
        }

        Assert.Equal(["a-two-songs", "b-one-song"], response.Artists.Select(a => a.ArtistId));
        Assert.Equal(["s1", "s2", "s3"], response.Artists[0].Songs.Select(s => s.SongId));
        Assert.Equal("video-1", response.Artists[0].Songs[0].ExternalSongId);
        Assert.Equal(3, response.Remaining);

        await using var check = Database.CreateContext();
        var leased = await check.Artists.AsNoTracking()
            .Where(a => a.NextImageAttemptAt == Now + GetPendingArtistImagesHandler.HandOutLease)
            .Select(a => a.ArtistId).OrderBy(id => id).ToListAsync();
        Assert.Equal(["a-two-songs", "b-one-song"], leased);
        Assert.Equal(Now.AddDays(3), (await check.Artists.AsNoTracking().SingleAsync(a => a.ArtistId == "c-backing-off")).NextImageAttemptAt);
    }

    [PostgresFact]
    public async Task AStoredPhoto_ShowsInTheFeed_AndATieIsSteppedThrough()
    {
        var tie = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var seed = Database.CreateContext())
        {
            seed.AddArtist("artist-a", version: tie);
            seed.AddArtist("artist-b", version: tie);
            seed.AddArtist("artist-c", version: tie);
            await seed.SaveChangesAsync();
        }

        await using (var context = Database.CreateContext())
        {
            var stored = await new SetArtistImageHandler(context, new FixedStore(), new ManualTimeProvider(Now))
                .Handle(new SetArtistImageCommand("artist-b", "deezer", false, [1]), CancellationToken.None);
            Assert.True(stored.IsOk);
        }

        await using var feed = Database.CreateContext();
        var page = (await new GetArtistsChangedHandler(feed)
            .Handle(new GetArtistsChangedQuery(tie, "artist-a"), CancellationToken.None)).Get();

        Assert.Equal(["artist-c", "artist-b"], page.Artists.Select(a => a.ArtistId));
        Assert.Equal("photo-hash", page.Artists[1].ImageHash);
        Assert.Equal(Now, page.Artists[1].Version);
        Assert.Equal(DateTimeKind.Utc, page.Artists[1].Version.Kind);
    }
}
