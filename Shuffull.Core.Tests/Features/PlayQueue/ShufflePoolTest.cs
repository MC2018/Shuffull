using Shuffull.Core.Features.PlayQueue;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Persistence;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Features.PlayQueue;

/// <summary>
/// The server's copy of the app's shuffle pool (Shuffull#157): the same songs as ShuffullApp's <c>getFilteredSong</c>
/// and <c>getRandomSongId</c> would draw from, for the filters a playlist or a Genre Jam sets.
/// </summary>
public class ShufflePoolTest : IDisposable
{
    internal static readonly DateTime T0 = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
    private readonly DatabaseFixture _database = new();

    public ShufflePoolTest()
    {
        Seed(_database.Context);
    }

    /// <summary>The library every pool test reads, shared with <see cref="ShufflePoolPostgresTest"/>.</summary>
    internal static void Seed(ShuffullContext context)
    {
        context.Users.AddRange(
            new User { UserId = "me", Username = "me", Version = T0, ServerHash = "hash" },
            new User { UserId = "other", Username = "other", Version = T0, ServerHash = "hash" });
        context.Artists.AddRange(new Artist { ArtistId = "bing", Name = "Bing" }, new Artist { ArtistId = "elvis", Name = "Elvis" });
        context.Tags.AddRange(new Genre { TagId = "jazz", Name = "Jazz" }, new Genre { TagId = "rock", Name = "Rock" },
            new Mood { TagId = "cosy", Name = "Cosy" });
        void Song(string id, string artist, string[] tags, int? heaviness, bool exploratory = false) =>
            AddSong(context, id, artist, tags, heaviness, exploratory);
        void Report(string id, string reporter, string hidden, SongDuplicateReportStatus status) =>
            AddReport(context, id, reporter, hidden, status);

        Song("white-xmas", artist: "bing", tags: ["jazz", "cosy"], heaviness: 2);
        Song("blue-xmas", artist: "elvis", tags: ["rock", "cosy"], heaviness: 6);
        Song("hound-dog", artist: "elvis", tags: ["rock"], heaviness: null);
        Song("audition", artist: "bing", tags: ["jazz"], heaviness: 2, exploratory: true);
        Song("hidden", artist: "bing", tags: ["jazz"], heaviness: 2);
        Song("disliked", artist: "bing", tags: ["jazz"], heaviness: 2);
        Song("unhidden", artist: "bing", tags: ["jazz"], heaviness: 2);
        context.UserSongs.Add(new UserSong { UserId = "me", SongId = "disliked", LikeStatus = LikeStatus.Dislike, LastPlayed = T0, Version = T0 });
        context.UserSongs.Add(new UserSong { UserId = "me", SongId = "white-xmas", LastPlayed = T0.AddDays(-1), Version = T0 });
        Report("r-hidden", "me", "hidden", SongDuplicateReportStatus.Pending);
        // Someone else's hide, and a merged report, hide nothing from me.
        Report("r-other", "other", "unhidden", SongDuplicateReportStatus.Pending);
        Report("r-merged", "me", "unhidden", SongDuplicateReportStatus.Merged);
        context.Playlists.AddRange(
            new Playlist { PlaylistId = "mix", UserId = "me", Name = "Mix", Version = T0 },
            new Playlist { PlaylistId = "theirs", UserId = "other", Name = "Theirs", Version = T0 });
        foreach (var songId in new[] { "white-xmas", "audition", "disliked" })
        {
            context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = $"mix-{songId}", PlaylistId = "mix", SongId = songId });
        }
        context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = "theirs-1", PlaylistId = "theirs", SongId = "hound-dog" });
        context.SaveChanges();
    }

    private static void AddSong(ShuffullContext context, string id, string artist, string[] tags, int? heaviness, bool exploratory)
    {
        context.Songs.Add(new Song
        {
            SongId = id, Name = id, FileHash = $"hash-{id}", FileExtension = ".mp3", Version = T0,
            Heaviness = heaviness, Exploratory = exploratory,
        });
        context.SongArtists.Add(new SongArtist { SongId = id, ArtistId = artist });
        foreach (var tag in tags)
        {
            context.SongTags.Add(new SongTag { SongTagId = $"{id}-{tag}", SongId = id, TagId = tag });
        }
    }

    private static void AddReport(ShuffullContext context, string id, string reporter, string hidden, SongDuplicateReportStatus status) =>
        context.SongDuplicateReports.Add(new SongDuplicateReport
        {
            ReportId = id, ReporterUserId = reporter, SongId = hidden, HiddenSongId = hidden, PairKey = $"{id}-{hidden}",
            Kind = SongDuplicateReportKind.DifferentVersion, Status = status, CreatedAt = T0, Version = T0,
        });

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private List<string> Pool(ShuffleScope scope) =>
        ShufflePool.Candidates(_database.CreateContext(), "me", scope).Select(c => c.SongId).ToList();

    private static ShuffleScope Jam(GenreJamFilters? white = null, GenreJamFilters? black = null, int? min = null, int? max = null) =>
        new(white ?? GenreJamFilters.Empty, black ?? GenreJamFilters.Empty, min, max);

    [Fact]
    public void APlaylist_PlaysItsSongs_AuditionsIncluded_LessDislikes_NeverPlayedFirst()
    {
        Assert.Equal(["audition", "white-xmas"], Pool(ShuffleScope.Playlist("mix")));
    }

    [Fact]
    public void SomeoneElsesPlaylist_ScopesInNothing()
    {
        Assert.Empty(Pool(ShuffleScope.Playlist("theirs")));
    }

    [Fact]
    public void AnArtistJam_LeavesOutAuditions_Dislikes_AndMyHiddenDuplicates()
    {
        Assert.Equal(["unhidden", "white-xmas"], Pool(Jam(GenreJamFilters.Empty with { ArtistIds = ["bing"] })));
    }

    [Fact]
    public void ArtistsAndPlaylists_EitherWillDo_ButEveryTagListMustMatch()
    {
        // Elvis OR my mix; then Cosy is required.
        var scope = Jam(GenreJamFilters.Empty with { ArtistIds = ["elvis"], PlaylistIds = ["mix"], MoodIds = ["cosy"] });

        Assert.Equal(["blue-xmas", "white-xmas"], Pool(scope));
    }

    [Fact]
    public void ABlacklist_LeavesOutAnyMatch()
    {
        var scope = Jam(black: GenreJamFilters.Empty with { GenreIds = ["jazz"], PlaylistIds = ["theirs"] });

        // "hound-dog" is only on someone else's playlist, so that blacklist doesn't touch it.
        Assert.Equal(["blue-xmas", "hound-dog"], Pool(scope));
    }

    [Fact]
    public void OnlyTheseLanguages_LeavesOutASongWithAnyOtherLanguage_WhileIncludeStillPlaysIt()
    {
        // Shuffull#160: "English only" keeps out an English + Japanese song, which including English still plays.
        var context = _database.Context;
        context.Tags.AddRange(new Language { TagId = "en", Name = "English" }, new Language { TagId = "ja", Name = "Japanese" },
            new Language { TagId = "ko", Name = "Korean" });
        AddSong(context, "en-song", "elvis", ["en", "rock"], heaviness: null, exploratory: false);
        AddSong(context, "mixed-song", "elvis", ["en", "ja"], heaviness: null, exploratory: false);
        AddSong(context, "ja-song", "elvis", ["ja"], heaviness: null, exploratory: false);
        AddSong(context, "late-tag", "elvis", ["en", "ko"], heaviness: null, exploratory: false);
        context.SaveChanges();
        var english = GenreJamFilters.Empty with { LanguageIds = ["en"] };

        Assert.Equal(["en-song", "late-tag", "mixed-song"], Pool(Jam(english)).Order());
        // Korean was never picked or excluded, and still keeps "late-tag" out; a Genre tag doesn't count as a language.
        Assert.Equal(["en-song"], Pool(Jam(english) with { LanguagesOnly = true }));
        // With no language picked the flag narrows nothing.
        Assert.Equal(Pool(Jam()), Pool(Jam() with { LanguagesOnly = true }));
    }

    [Fact]
    public void AHeavinessBound_LeavesOutSongsWithNoHeaviness()
    {
        Assert.Equal(["blue-xmas"], Pool(Jam(min: 5)));
        Assert.Equal(["unhidden", "white-xmas"], Pool(Jam(max: 5)));
    }

    [Fact]
    public async Task TheLibrary_IsEverySongLessAuditionsDislikesAndHides_InIdOrder()
    {
        var picks = new List<string?>();
        foreach (var roll in new[] { 0.0, 0.25, 0.5, 0.75, 0.99 })
        {
            picks.Add(await ShufflePool.RandomLibrarySongAsync(_database.CreateContext(), "me", [], () => roll, default));
        }

        Assert.Equal(["blue-xmas", "hound-dog", "unhidden", "white-xmas", "white-xmas"], picks);
    }

    [Fact]
    public async Task ALibraryPick_ReRollsASongAlreadyLinedUp_ThreeTimesAtMost()
    {
        var rolls = new Queue<double>([0.0, 0.0, 0.3]);
        Assert.Equal("hound-dog", await ShufflePool.RandomLibrarySongAsync(_database.CreateContext(), "me", ["blue-xmas"], rolls.Dequeue, default));

        // Three misses in a row and it settles for the last.
        Assert.Equal("blue-xmas", await ShufflePool.RandomLibrarySongAsync(_database.CreateContext(), "me", ["blue-xmas"], () => 0.0, default));
    }
}
