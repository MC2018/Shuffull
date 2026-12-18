using Shuffull.Core.Features.PlayQueue;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Tests.Infrastructure;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Features.PlayQueue;

/// <summary>
/// The shuffle pool's queries on real Postgres, which translates them differently from SQLite: the left join for play
/// records, the NOT EXISTS over duplicate reports, and the sort on <c>LastPlayed ?? DateTime.MinValue</c>, where
/// Npgsql stores <see cref="DateTime.MinValue"/> as <c>-infinity</c>. Same library as <see cref="ShufflePoolTest"/>,
/// plus an import-seeded play record. Skipped unless SHUFFULL_TEST_POSTGRES is set.
/// </summary>
public class ShufflePoolPostgresTest : IAsyncLifetime
{
    private PostgresDatabase? _database;

    private PostgresDatabase Database => _database ?? throw new InvalidOperationException("Postgres is not configured.");

    public async Task InitializeAsync()
    {
        if (PostgresFactAttribute.BaseConnectionString is not { Length: > 0 } baseConnectionString)
        {
            return;
        }

        _database = await PostgresDatabase.CreateAsync(baseConnectionString);
        await using var context = _database.CreateContext();
        ShufflePoolTest.Seed(context);
        // An import seeds a play record at DateTime.MinValue: never played, as the app reads it.
        context.UserSongs.Add(new UserSong { UserId = "me", SongId = "blue-xmas", LastPlayed = DateTime.MinValue, Version = ShufflePoolTest.T0 });
        context.UserSongs.Add(new UserSong { UserId = "me", SongId = "hound-dog", LastPlayed = ShufflePoolTest.T0, Version = ShufflePoolTest.T0 });
        await context.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    private List<ShuffleCandidate> Pool(ShuffleScope scope) =>
        ShufflePool.Candidates(Database.CreateContext(), "me", scope).ToList();

    private static ShuffleScope Artists(params string[] artistIds) =>
        new(GenreJamFilters.Empty with { ArtistIds = [.. artistIds] }, GenreJamFilters.Empty, null, null);

    [PostgresFact]
    public void Pools_MatchSqlite_WithTheSeededPlayRecordSortedAsNeverPlayed()
    {
        Assert.Equal(["audition", "white-xmas"], Pool(ShuffleScope.Playlist("mix")).Select(c => c.SongId));
        Assert.Equal(["unhidden", "white-xmas"], Pool(Artists("bing")).Select(c => c.SongId));

        var elvis = Pool(Artists("elvis"));
        Assert.Equal(["blue-xmas", "hound-dog"], elvis.Select(c => c.SongId));
        Assert.Equal(DateTime.MinValue, elvis[0].LastPlayed);
        Assert.False(ShuffleWindow.HasBeenPlayed(elvis[0]));
        Assert.True(ShuffleWindow.HasBeenPlayed(elvis[1]));
    }

    [PostgresFact]
    public async Task TheLibrary_LeavesOutAuditionsDislikesAndHides()
    {
        var picks = new List<string?>();
        foreach (var roll in new[] { 0.0, 0.25, 0.5, 0.75, 0.99 })
        {
            picks.Add(await ShufflePool.RandomLibrarySongAsync(Database.CreateContext(), "me", [], () => roll, default));
        }

        Assert.Equal(["blue-xmas", "hound-dog", "unhidden", "white-xmas", "white-xmas"], picks);
    }
}
