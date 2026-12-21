using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Features.Songs.ApplySongTags;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Tests.Infrastructure;
using Shuffull.Metadata.Models;
using Shuffull.Metadata.Services.AI;
using Shuffull.Metadata.Tools;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Features.Songs;

/// <summary>
/// The producer write-back. The load-bearing assertions are the things it must NOT do: never lock the song
/// (which would exclude it from all future upgrades), never touch curator-owned name/artists, and never accept
/// tags without provenance (which would leave the song re-queueing forever).
/// </summary>
public class ApplySongTagsHandlerTest : IDisposable
{
    private readonly DatabaseFixture _database;

    public ApplySongTagsHandlerTest() => _database = new DatabaseFixture();

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private static ModelStrengths Strengths() => new(new Dictionary<string, int>
    {
        ["weak-model"] = 10,
        ["strong-model"] = 30,
    });

    private static GeneratedSongTags Tags(params string[] genres)
        => new([.. genres], [], ["English"], "2010s", ["Energetic"], 7, null);

    private async Task<Song> SeedAsync(string? tagModel = null, bool locked = false, string name = "Original Name",
                                       int tagRevision = TagRevision.Current, bool? taggedWithLyrics = null,
                                       string? plainLyrics = null)
    {
        var song = new Song
        {
            SongId = IdGenerator.Generate(),
            Name = name,
            FileExtension = ".mp3",
            FileHash = IdGenerator.Generate(),
            TagModel = tagModel,
            TagRevision = tagRevision,
            TaggedWithLyrics = taggedWithLyrics,
            PlainLyrics = plainLyrics,
            MetadataLocked = locked,
            Version = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        _database.Context.Songs.Add(song);
        await _database.Context.SaveChangesAsync();
        return song;
    }

    private Task<Result<ApplySongTagsResponse>> RunAsync(string songId, GeneratedSongTags tags, string model,
                                                         int tagRevision = TagRevision.Current,
                                                         bool? taggedWithLyrics = null)
        => new ApplySongTagsHandler(_database.Context, Strengths())
            .Handle(new ApplySongTagsCommand(songId, tags, model, tagRevision, taggedWithLyrics), CancellationToken.None);

    [Fact]
    public async Task WithLyrics_OnASongTaggedWithout_IsAcceptedAtTheSameModelAndRevision()
    {
        // The lyrics are the upgrade (Shuffull#166): same model, same prompt, but now it can hear the language.
        var song = await SeedAsync(tagModel: "weak-model", taggedWithLyrics: false, plainLyrics: "Tanssii ja laulaa");

        var result = await RunAsync(song.SongId, Tags("Electronic"), "weak-model", taggedWithLyrics: true);

        Assert.True(result.IsOk);
        var reloaded = await ReloadAsync(song.SongId);
        Assert.True(reloaded.TaggedWithLyrics);
        Assert.Equal("weak-model", reloaded.TagModel);
    }

    [Theory]
    [InlineData(null, "weak-model", "Tanssii ja laulaa")]   // a producer that doesn't say
    [InlineData(false, "weak-model", "Tanssii ja laulaa")]  // it didn't have them either
    [InlineData(true, "weak-model", null)]                  // the lyrics were taken off since the hand-out
    public async Task LyricsRetag_IsRefused(bool? sentWithLyrics, string model, string? songLyrics)
    {
        var song = await SeedAsync(tagModel: "weak-model", taggedWithLyrics: false, plainLyrics: songLyrics);

        Assert.True((await RunAsync(song.SongId, Tags("Electronic"), model, taggedWithLyrics: sentWithLyrics)).IsError);
        Assert.False((await ReloadAsync(song.SongId)).TaggedWithLyrics);
    }

    [Fact]
    public async Task LyricsRetag_FromAWeakerModel_IsRefused()
    {
        var song = await SeedAsync(tagModel: "strong-model", taggedWithLyrics: false, plainLyrics: "Tanssii ja laulaa");

        Assert.True((await RunAsync(song.SongId, Tags("Electronic"), "weak-model", taggedWithLyrics: true)).IsError);
        Assert.Equal("strong-model", (await ReloadAsync(song.SongId)).TagModel);
    }

    [Fact]
    public async Task LyricsRetag_FromAnOlderRevision_IsRefused()
    {
        var song = await SeedAsync(tagModel: "weak-model", taggedWithLyrics: false, plainLyrics: "Tanssii ja laulaa");

        var result = await RunAsync(song.SongId, Tags("Electronic"), "weak-model", tagRevision: TagRevision.Current - 1,
                                    taggedWithLyrics: true);

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task AnyAcceptedWrite_StoresTheLyricsFlagAsSent_NullIncluded()
    {
        // The new tags replace the old ones, so what was true of the old ones is not carried over. A producer that
        // doesn't say leaves it unknown, which never re-queues the song.
        var song = await SeedAsync(tagModel: "weak-model", taggedWithLyrics: true, plainLyrics: "Tanssii ja laulaa");

        Assert.True((await RunAsync(song.SongId, Tags("Rock"), "strong-model")).IsOk);

        Assert.Null((await ReloadAsync(song.SongId)).TaggedWithLyrics);
    }

    [Fact]
    public async Task SameModel_NewerRevision_RescoresAndStampsTheRevision()
    {
        var song = await SeedAsync(tagModel: "weak-model", tagRevision: TagRevision.Current - 1);

        var result = await RunAsync(song.SongId, Tags("Rock"), "weak-model");

        Assert.True(result.IsOk);
        var reloaded = await ReloadAsync(song.SongId);
        Assert.Equal(TagRevision.Current, reloaded.TagRevision);
        Assert.Equal(7, reloaded.Heaviness);
    }

    [Fact]
    public async Task NewerRevision_WithNoScore_ClearsTheOldScaleScore()
    {
        // The old value is on the previous revision's scale. Keeping it while marking the song current would pass
        // it off as a current score for good.
        var song = await SeedAsync(tagModel: "weak-model", tagRevision: TagRevision.Current - 1);
        song.Heaviness = 9;
        await _database.Context.SaveChangesAsync();

        var result = await RunAsync(song.SongId, Tags("Rock") with { Heaviness = null }, "weak-model");

        Assert.True(result.IsOk);
        var reloaded = await ReloadAsync(song.SongId);
        Assert.Null(reloaded.Heaviness);
        Assert.Equal(TagRevision.Current, reloaded.TagRevision);
    }

    [Fact]
    public async Task SameRevision_WithNoScore_KeepsTheScore()
    {
        var song = await SeedAsync(tagModel: "weak-model");
        song.Heaviness = 6;
        await _database.Context.SaveChangesAsync();

        Assert.True((await RunAsync(song.SongId, Tags("Rock") with { Heaviness = null }, "strong-model")).IsOk);

        Assert.Equal(6, (await ReloadAsync(song.SongId)).Heaviness);
    }

    [Fact]
    public async Task SameModel_SameRevision_IsRefused()
    {
        // Otherwise every cycle would rewrite the song and bump its Version (Shuffull#40).
        var song = await SeedAsync(tagModel: "weak-model");

        Assert.True((await RunAsync(song.SongId, Tags("Rock"), "weak-model")).IsError);
    }

    [Fact]
    public async Task WeakerModel_NewerRevision_IsRefused()
    {
        // A re-score must not quietly downgrade provenance; the queue sends such songs to the strong tier.
        var song = await SeedAsync(tagModel: "strong-model", tagRevision: TagRevision.Current - 1);

        var result = await RunAsync(song.SongId, Tags("Rock"), "weak-model");

        Assert.True(result.IsError);
        Assert.Equal("strong-model", (await ReloadAsync(song.SongId)).TagModel);
    }

    [Fact]
    public async Task LockedSong_NewerRevision_IsRefused()
    {
        var song = await SeedAsync(tagModel: "weak-model", locked: true, tagRevision: TagRevision.Current - 1);

        Assert.True((await RunAsync(song.SongId, Tags("Rock"), "weak-model")).IsError);
    }

    [Fact]
    public async Task ModelUpgrade_FromAnOlderRevisionProducer_LeavesTheSongDueForARescore()
    {
        // A producer that predates revisions sends 0. Its tags came from the old prompt, so the song should
        // still read as behind afterwards rather than be marked current.
        var song = await SeedAsync(tagModel: "weak-model");

        var result = await RunAsync(song.SongId, Tags("Rock"), "strong-model", tagRevision: 0);

        Assert.True(result.IsOk);
        Assert.Equal(0, (await ReloadAsync(song.SongId)).TagRevision);
    }

    private async Task<Song> ReloadAsync(string songId)
    {
        _database.Context.ChangeTracker.Clear();
        return await _database.Context.Songs.Include(s => s.SongTags).AsNoTracking().SingleAsync(s => s.SongId == songId);
    }

    [Fact]
    public async Task WritesTags_StampsTagModel_AndBumpsVersion()
    {
        var song = await SeedAsync();
        var before = song.Version;

        var result = await RunAsync(song.SongId, Tags("Rock", "Pop"), "weak-model");

        Assert.True(result.IsOk);
        var reloaded = await ReloadAsync(song.SongId);
        Assert.Equal("weak-model", reloaded.TagModel);
        Assert.True(reloaded.Version > before);
        Assert.NotEmpty(reloaded.SongTags);
    }

    [Fact]
    public async Task NeverLocksTheSong()
    {
        // Locking here would quietly exclude the song from every future upgrade — the exact trap that makes
        // UpdateSong the wrong door for a producer.
        var song = await SeedAsync();

        await RunAsync(song.SongId, Tags("Rock"), "weak-model");

        Assert.False((await ReloadAsync(song.SongId)).MetadataLocked);
    }

    [Fact]
    public async Task LeavesCuratorOwnedNameAlone()
    {
        var song = await SeedAsync(name: "Curator Cleaned Title");

        await RunAsync(song.SongId, Tags("Rock"), "weak-model");

        Assert.Equal("Curator Cleaned Title", (await ReloadAsync(song.SongId)).Name);
    }

    [Fact]
    public async Task ReplacesPreviousTagsRatherThanAccumulating()
    {
        var song = await SeedAsync();
        await RunAsync(song.SongId, Tags("Rock"), "weak-model");
        var firstCount = (await ReloadAsync(song.SongId)).SongTags.Count;

        await RunAsync(song.SongId, Tags("Jazz"), "strong-model");
        var reloaded = await ReloadAsync(song.SongId);

        Assert.Equal(firstCount, reloaded.SongTags.Count); // same shape, not doubled
        Assert.Equal("strong-model", reloaded.TagModel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RejectsTagsWithoutProvenance(string model)
    {
        var song = await SeedAsync();

        var result = await RunAsync(song.SongId, Tags("Rock"), model);

        Assert.True(result.IsError);
        Assert.Empty((await ReloadAsync(song.SongId)).SongTags);
    }

    [Fact]
    public async Task RejectsLockedSong_WhenNotAnUpgrade()
    {
        var song = await SeedAsync(tagModel: "strong-model", locked: true);

        var result = await RunAsync(song.SongId, Tags("Rock"), "weak-model");

        Assert.True(result.IsError);
        Assert.Contains("curator-locked", result.GetError().Message);
        Assert.Equal("strong-model", (await ReloadAsync(song.SongId)).TagModel);
    }

    [Fact]
    public async Task RejectsLockedSong_WithNoPriorModel()
    {
        // Hand-tagged by a person: nothing to upgrade FROM, so the weak model must not overwrite it.
        var song = await SeedAsync(tagModel: null, locked: true);

        Assert.True((await RunAsync(song.SongId, Tags("Rock"), "weak-model")).IsError);
    }

    [Fact]
    public async Task AllowsLockedSong_WhenItIsAGenuineUpgrade()
    {
        var song = await SeedAsync(tagModel: "weak-model", locked: true);

        var result = await RunAsync(song.SongId, Tags("Rock"), "strong-model");

        Assert.True(result.IsOk);
        var reloaded = await ReloadAsync(song.SongId);
        Assert.Equal("strong-model", reloaded.TagModel);
        Assert.True(reloaded.MetadataLocked); // the lock itself survives
    }

    [Theory]
    [InlineData("weak-model", "weak-model")]   // the same model again
    [InlineData("strong-model", "weak-model")] // a downgrade
    public async Task RejectsUnlockedSong_WhenNotAnUpgrade_AndLeavesVersionAlone(string current, string incoming)
    {
        // Shuffull#40: a producer whose model is weaker than the site's tier target had every write accepted, so
        // the song stayed behind, came straight back, and was rewritten with a new Version on every cycle,
        // forcing every client to re-sync it. A write that upgrades nothing is refused instead.
        var song = await SeedAsync(tagModel: current);
        var before = song.Version;

        var result = await RunAsync(song.SongId, Tags("Rock"), incoming);

        Assert.True(result.IsError);
        Assert.Contains("not an upgrade", result.GetError().Message);
        var reloaded = await ReloadAsync(song.SongId);
        Assert.Equal(current, reloaded.TagModel);
        Assert.Equal(before, reloaded.Version);
    }

    [Fact]
    public async Task ASuccessfulWrite_ResetsTagAttempts()
    {
        // The queue backs a song off longer with every miss. A song that was finally tagged starts clean, so if
        // it falls behind again later (a like earns it the strong model) it is offered on the next pass.
        var song = await SeedAsync();
        song.TagAttempts = 8;
        song.NextTagAttemptAt = DateTime.UtcNow.AddHours(12);
        await _database.Context.SaveChangesAsync();

        Assert.True((await RunAsync(song.SongId, Tags("Rock"), "weak-model")).IsOk);

        var reloaded = await ReloadAsync(song.SongId);
        Assert.Equal(0, reloaded.TagAttempts);
        Assert.Null(reloaded.NextTagAttemptAt);
    }

    [Fact]
    public async Task UnknownSongIsAnError()
    {
        var result = await RunAsync("does-not-exist", Tags("Rock"), "weak-model");

        Assert.True(result.IsError);
        Assert.Equal(ErrorKind.NotFound, ResultErrors.KindOf(result.GetError()));
    }
}
