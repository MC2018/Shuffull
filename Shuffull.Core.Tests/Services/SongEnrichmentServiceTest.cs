using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Nut.Results;
using Shuffull.Metadata.Models.AI;
using Shuffull.Metadata.Services.AI;
using Shuffull.Api.Services;
using Shuffull.Core.Features.Songs.GetPendingTagSongs;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Services;
using Shuffull.Core.Tests.Infrastructure;
using Shuffull.Metadata.Tools;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Services;

/// <summary>
/// Exercises SongEnrichmentService.EnrichSongCoreAsync (the on-demand re-tag primitive) against the in-memory
/// SQLite fixture with a scripted engine: tag-join rewrite + provenance stamping, the MetadataLocked guard,
/// the stored-year era override, and the BPM plausibility rule.
/// </summary>
public class SongEnrichmentServiceTest : IDisposable
{
    private readonly DatabaseFixture _database;

    public SongEnrichmentServiceTest()
    {
        _database = new DatabaseFixture();
    }

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Scripted engine: returns fixed responses and records the requests it saw.</summary>
    private sealed class FakeAiService : IAIService
    {
        public List<string> MainGenres { get; init; } = ["Electronic"];
        public List<string> SubGenres { get; init; } = ["House"];
        public GenerateOtherSongDetailsResponse Other { get; init; } =
            new("2020s", ["Instrumental"], ["Energetic"], 7, [], TrueBpm: 175, BpmRecognized: true);

        public GenerateMainGenresRequest? SeenMainRequest { get; private set; }
        public GenerateSubGenresRequest? SeenSubRequest { get; private set; }
        public GenerateOtherSongDetailsRequest? SeenOtherRequest { get; private set; }

        public Task<Result<GenerateMainGenresResponse>> GenerateMainGenresAsync(GenerateMainGenresRequest request, CancellationToken cancellationToken = default!)
        {
            SeenMainRequest = request;
            return Task.FromResult(Result.Ok(new GenerateMainGenresResponse(MainGenres)));
        }

        public Task<Result<GenerateSubGenresResponse>> GenerateSubGenresAsync(GenerateSubGenresRequest request, CancellationToken cancellationToken = default!)
        {
            SeenSubRequest = request;
            return Task.FromResult(Result.Ok(new GenerateSubGenresResponse(SubGenres)));
        }

        public Task<Result<GenerateOtherSongDetailsResponse>> GenerateOtherSongDetailsAsync(GenerateOtherSongDetailsRequest request, CancellationToken cancellationToken = default!)
        {
            SeenOtherRequest = request;
            return Task.FromResult(Result.Ok(Other));
        }
    }

    /// <summary>Seeds the genre vocabulary: Electronic (main, subs House/Techno) and Rock (main, sub Rock).</summary>
    private async Task SeedGenresAsync()
    {
        var electronic = new Genre { TagId = IdGenerator.Generate(), Name = "Electronic" };
        var house = new Genre { TagId = IdGenerator.Generate(), Name = "House" };
        var techno = new Genre { TagId = IdGenerator.Generate(), Name = "Techno" };
        var rock = new Genre { TagId = IdGenerator.Generate(), Name = "Rock" };
        _database.Context.AddRange(electronic, house, techno, rock);
        _database.Context.AddRange(
            new GenreRelation { GenreRelationId = IdGenerator.Generate(), MainGenre = electronic, SubGenre = house },
            new GenreRelation { GenreRelationId = IdGenerator.Generate(), MainGenre = electronic, SubGenre = techno },
            new GenreRelation { GenreRelationId = IdGenerator.Generate(), MainGenre = rock, SubGenre = rock });
        await _database.Context.SaveChangesAsync();
    }

    private async Task<Song> SeedSongAsync(bool locked = false, int? measuredBpm = 128, int? originalReleaseYear = null, bool exploratory = false,
        string? plainLyrics = null, bool instrumental = false)
    {
        var song = new Song
        {
            SongId = IdGenerator.Generate(),
            Name = "Test Song",
            FileExtension = ".mp3",
            FileHash = IdGenerator.Generate(),
            MetadataLocked = locked,
            MeasuredBpm = measuredBpm,
            Bpm = measuredBpm,
            OriginalReleaseYear = originalReleaseYear,
            Exploratory = exploratory,
            PlainLyrics = plainLyrics,
            LyricsInstrumental = instrumental,
            TagModel = "old-weak-model",
            TagAttempts = 4,
            NextTagAttemptAt = DateTime.UtcNow.AddMinutes(30),
            Version = DateTime.UtcNow.AddDays(-30),
        };
        var artist = new Artist { ArtistId = IdGenerator.Generate(), Name = "Test Artist" };
        _database.Context.Add(song);
        _database.Context.Add(artist);
        _database.Context.Add(new SongArtist { SongId = song.SongId, ArtistId = artist.ArtistId });

        // A stale machine tag from the previous model (a distinct name, not in the vocab); enrichment replaces it.
        var oldTag = new Mood { TagId = IdGenerator.Generate(), Name = "StaleOldMood" };
        _database.Context.Add(oldTag);
        _database.Context.Add(new SongTag { SongTagId = IdGenerator.Generate(), SongId = song.SongId, TagId = oldTag.TagId });
        await _database.Context.SaveChangesAsync();
        return song;
    }

    private Task<Result<SongEnrichmentStatus>> EnrichAsync(FakeAiService ai, string songId) =>
        SongEnrichmentService.EnrichSongCoreAsync(
            _database.Context, ai, "strong-model-x",
            candidateMoods: ["Energetic", "Chill"], candidateThemes: ["Anime"],
            songId, CancellationToken.None);

    [Fact]
    public async Task Enrich_RewritesTagsAndStampsProvenance()
    {
        await SeedGenresAsync();
        var song = await SeedSongAsync();
        var ai = new FakeAiService();

        var result = await EnrichAsync(ai, song.SongId);

        Assert.True(result.IsOk);
        Assert.Equal(SongEnrichmentStatus.Enriched, result.Get());

        var tagNames = await _database.Context.SongTags
            .Where(st => st.SongId == song.SongId)
            .Join(_database.Context.Tags, st => st.TagId, t => t.TagId, (st, t) => t.Name)
            .ToListAsync();
        Assert.Contains("Electronic", tagNames);
        Assert.Contains("House", tagNames);
        Assert.Contains("Instrumental", tagNames);
        Assert.Contains("2020s", tagNames);
        Assert.Contains("Energetic", tagNames);
        Assert.DoesNotContain("StaleOldMood", tagNames); // the stale machine tag is gone

        var updated = await _database.Context.Songs.AsNoTracking().SingleAsync(s => s.SongId == song.SongId);
        Assert.Equal("strong-model-x", updated.TagModel);
        Assert.Equal(TagRevision.Current - 1, updated.TagRevision); // no grit or density: left for the producer (Shuffull#73)
        Assert.Equal(0, updated.TagAttempts);     // freshly tagged, so the producer queue's backoff starts over
        Assert.Null(updated.NextTagAttemptAt);
        Assert.Equal(7, updated.Heaviness);
        Assert.Equal(175, updated.Bpm); // plausible TrueBpm wins over the measured 128
        Assert.True(updated.Version > DateTime.UtcNow.AddDays(-1));

        // The engine saw the stored measured tempo and the narrowed sub-candidates.
        Assert.Equal(128, ai.SeenOtherRequest!.MeasuredBpm);
        Assert.Equal(["House", "Techno"], ai.SeenSubRequest!.SubGenres.Order().ToList());
        Assert.Equal(["Energetic", "Chill"], ai.SeenOtherRequest!.CandidateMoods);
    }

    [Theory]
    [InlineData("first line\nsecond line", false, true)]
    [InlineData(null, false, false)]
    [InlineData("   ", false, false)]
    [InlineData("first line", true, false)]   // instrumental: the prompt got the sentinel, not the text
    public async Task Enrich_StampsWhetherThePromptHadLyrics(string? plainLyrics, bool instrumental, bool expected)
    {
        // false is what lets songs/pending-tags offer the song again once lyrics arrive; true takes it off for good.
        await SeedGenresAsync();
        var song = await SeedSongAsync(plainLyrics: plainLyrics, instrumental: instrumental);

        Assert.True((await EnrichAsync(new FakeAiService(), song.SongId)).IsOk);

        var updated = await _database.Context.Songs.AsNoTracking().SingleAsync(s => s.SongId == song.SongId);
        Assert.Equal(expected, updated.TaggedWithLyrics);
    }

    [Fact]
    public async Task Enrich_LeavesSongForTheProducerToRescore()
    {
        // The site's heaviness prompt has no grit or density, so a song it scores must come back to the producer
        // once, on a tier no weaker than the model that tagged it (Shuffull#73).
        await SeedGenresAsync();
        var song = await SeedSongAsync();
        Assert.True((await EnrichAsync(new FakeAiService(), song.SongId)).IsOk);

        var strengths = new ModelStrengths(new Dictionary<string, int> { ["weak-model"] = 10, ["strong-model-x"] = 30 });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Tiers:Weak"] = "OpenAI",
            ["AI:Tiers:Strong"] = "OpenAI",
            ["AI:OpenAI:WeakModelName"] = "weak-model",
            ["AI:OpenAI:StrongModelName"] = "strong-model-x",
        }).Build();
        var pending = (await new GetPendingTagSongsHandler(_database.Context, strengths, config, new RecordingHealthSignals(), TimeProvider.System)
            .Handle(new GetPendingTagSongsQuery(25), CancellationToken.None)).Get();

        var offered = Assert.Single(pending.Songs);
        Assert.Equal(song.SongId, offered.SongId);
        Assert.Equal(TagTiers.Strong, offered.Tier);
    }

    [Fact]
    public async Task Enrich_SkipsMetadataLockedUntouched()
    {
        await SeedGenresAsync();
        var song = await SeedSongAsync(locked: true);

        var result = await EnrichAsync(new FakeAiService(), song.SongId);

        Assert.True(result.IsOk);
        Assert.Equal(SongEnrichmentStatus.SkippedMetadataLocked, result.Get());
        var untouched = await _database.Context.Songs.AsNoTracking().SingleAsync(s => s.SongId == song.SongId);
        Assert.Equal("old-weak-model", untouched.TagModel);
    }

    [Fact]
    public async Task Enrich_StoredYearOverridesModelEra()
    {
        await SeedGenresAsync();
        var song = await SeedSongAsync(originalReleaseYear: 1997);
        var ai = new FakeAiService(); // model claims 2020s

        var result = await EnrichAsync(ai, song.SongId);

        Assert.True(result.IsOk);
        var tagNames = await _database.Context.SongTags
            .Where(st => st.SongId == song.SongId)
            .Join(_database.Context.Tags, st => st.TagId, t => t.TagId, (st, t) => t.Name)
            .ToListAsync();
        Assert.Contains("1990s", tagNames);
        Assert.DoesNotContain("2020s", tagNames);
    }

    [Fact]
    public async Task Enrich_ImplausibleTrueBpm_KeepsMeasured()
    {
        await SeedGenresAsync();
        var song = await SeedSongAsync(measuredBpm: 128);
        var ai = new FakeAiService
        {
            Other = new GenerateOtherSongDetailsResponse("2010s", ["Instrumental"], [], 5, [], TrueBpm: 20, BpmRecognized: false),
        };

        var result = await EnrichAsync(ai, song.SongId);

        Assert.True(result.IsOk);
        var updated = await _database.Context.Songs.AsNoTracking().SingleAsync(s => s.SongId == song.SongId);
        Assert.Equal(128, updated.Bpm);
    }

    [Fact]
    public async Task Enrich_MissingSong_Errors()
    {
        var result = await EnrichAsync(new FakeAiService(), "no-such-song");
        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Enrich_PinsEngineToTheRequestedModel_AndStampsIt()
    {
        // A weak-tier enrichment (audition Keep) must run the weak model on EVERY engine call — the
        // ModelOverride pins it so the engine's own strong default can't leak in — and stamp that same
        // model as TagModel, so the song correctly reads as stale-vs-strong for a later upgrade.
        await SeedGenresAsync();
        var song = await SeedSongAsync(exploratory: true);
        var ai = new FakeAiService();

        var result = await SongEnrichmentService.EnrichSongCoreAsync(
            _database.Context, ai, "weak-model-y",
            candidateMoods: ["Energetic"], candidateThemes: [],
            song.SongId, CancellationToken.None);

        Assert.True(result.IsOk);
        Assert.Equal("weak-model-y", ai.SeenMainRequest!.ModelOverride);
        Assert.Equal("weak-model-y", ai.SeenSubRequest!.ModelOverride);
        Assert.Equal("weak-model-y", ai.SeenOtherRequest!.ModelOverride);

        var updated = await _database.Context.Songs.AsNoTracking().SingleAsync(s => s.SongId == song.SongId);
        Assert.Equal("weak-model-y", updated.TagModel);
        Assert.False(updated.Exploratory); // a weak Keep still promotes out of audition
    }

    [Fact]
    public async Task Enrich_PromotesExploratorySong()
    {
        await SeedGenresAsync();
        var song = await SeedSongAsync(exploratory: true);

        var result = await EnrichAsync(new FakeAiService(), song.SongId);

        Assert.True(result.IsOk);
        var updated = await _database.Context.Songs.AsNoTracking().SingleAsync(s => s.SongId == song.SongId);
        Assert.False(updated.Exploratory); // keeping/enriching promotes it out of audition state
        Assert.Equal("strong-model-x", updated.TagModel);
    }

    [Fact]
    public void LyricsContext_PrefersPlain_StripsLrc_AndFlagsInstrumental()
    {
        Assert.Equal("The track is instrumental (no lyrics).",
            SongEnrichmentService.BuildLyricsContext(new Song { LyricsInstrumental = true }));

        var fromPlain = SongEnrichmentService.BuildLyricsContext(new Song { PlainLyrics = "line one\nline two" });
        Assert.Equal("Lyrics:\nline one\nline two", fromPlain);

        var fromSynced = SongEnrichmentService.BuildLyricsContext(new Song { SyncedLyrics = "[00:01.00]hello\n[00:02.00]world" });
        Assert.Equal("Lyrics:\nhello\nworld", fromSynced);

        Assert.Null(SongEnrichmentService.BuildLyricsContext(new Song()));
    }
}
