using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Migrations;

/// <summary>
/// The migration that adds artist photos (Shuffull#164) also adds Artist.Version, which the app's artist sync pages
/// on. Every existing artist must get its own Version (house rule: a bulk write gives every row its own Version), and
/// none may sit ahead of now, or an artist created after the migration could sort before it. Skipped unless
/// SHUFFULL_TEST_POSTGRES is set.
/// </summary>
public class AddArtistImagesMigrationTest : IAsyncLifetime
{
    private const string PreviousMigration = "20261218223149_AddGenreJamLanguagesOnly";

    private PostgresDatabase? _database;

    private PostgresDatabase Database => _database ?? throw new InvalidOperationException("Postgres is not configured.");

    public async Task InitializeAsync()
    {
        if (PostgresFactAttribute.BaseConnectionString is { Length: > 0 } baseConnectionString)
        {
            _database = await PostgresDatabase.CreateAsync(baseConnectionString, PreviousMigration);
        }
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    [PostgresFact]
    public async Task ExistingArtists_GetDistinctVersions_NoneInTheFuture_AndNoPhoto()
    {
        // Plain SQL naming only the columns that exist at PreviousMigration.
        await using (var connection = await Database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand("""
            INSERT INTO "Artists" ("ArtistId", "Name")
            SELECT 'artist-' || lpad(i::text, 4, '0'), 'Artist ' || i FROM generate_series(1, 1200) AS i;
            """, connection))
        {
            await command.ExecuteNonQueryAsync();
        }

        var before = DateTime.UtcNow.AddSeconds(-5);
        await using (var context = Database.CreateContext())
        {
            await context.GetService<IMigrator>().MigrateAsync();
        }
        var after = DateTime.UtcNow.AddSeconds(5);

        await using var check = Database.CreateContext();
        var artists = await check.Artists.AsNoTracking().ToListAsync();
        Assert.Equal(1200, artists.Count);
        Assert.Equal(1200, artists.Select(a => a.Version).Distinct().Count());
        Assert.All(artists, a =>
        {
            Assert.InRange(a.Version, before, after);
            Assert.Null(a.ImageHash);
            Assert.Null(a.NextImageAttemptAt);
            Assert.Equal(0, a.ImageAttempts);
        });
    }
}
