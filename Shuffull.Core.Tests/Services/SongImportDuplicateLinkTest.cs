using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Api.Services;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Features.Playlists.DeletePlaylist;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Features.SongRequests;
using Shuffull.Core.Features.Songs.GetPendingTagSongs;
using Shuffull.Core.Tests.Infrastructure;
using static Shuffull.Core.Tests.Infrastructure.SongImportHarness;
using Shuffull.Core.Tools;
using Shuffull.Metadata.Tools;

namespace Shuffull.Core.Tests.Services;

/// <summary>
/// A duplicate import still links the song it matched to the user and playlist it was for (MC2018/Shuffull#56).
/// The existing song's audio, tags and metadata are left alone; a liked import, or one that isn't an audition, only
/// promotes it out of Exploratory.
/// </summary>
public class SongImportDuplicateLinkTest : IDisposable
{
    private static readonly byte[] AudioBytes = Mp3Frames();
    private static readonly string AudioHash = Hasher.ShaHash(AudioBytes).Substring(0, 32);
    private static readonly DateTime SongVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly DatabaseFixture _database = new();

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<User> SeedUserAsync(string name)
    {
        var user = new User { UserId = $"user-{name}", Username = name, Version = SongVersion, ServerHash = "server-hash" };
        _database.Context.Users.Add(user);
        await _database.Context.SaveChangesAsync();
        return user;
    }

    private async Task<Playlist> SeedPlaylistAsync(string userId, string name, bool isExploratory = false)
    {
        var playlist = new Playlist
        {
            PlaylistId = $"playlist-{name}",
            UserId = userId,
            Name = name,
            PercentUntilReplayable = 0.9m,
            IsExploratory = isExploratory,
            Version = SongVersion,
        };
        _database.Context.Playlists.Add(playlist);
        await _database.Context.SaveChangesAsync();
        return playlist;
    }

    /// <summary>User A's kept, tagged song, in A's library and one of A's playlists.</summary>
    private async Task<Song> SeedOwnedSongAsync(string ownerId, bool exploratory = false)
    {
        var song = new Song
        {
            SongId = "song-1",
            Name = "Everybody Wants You",
            FileExtension = ".mp3",
            FileHash = AudioHash,
            ExternalSongId = "yt-1",
            Exploratory = exploratory,
            TagModel = "gpt-5.6-terra",
            MetadataLocked = true,
            Version = SongVersion,
        };
        var playlist = await SeedPlaylistAsync(ownerId, "A's mix");
        _database.Context.Songs.Add(song);
        _database.Context.PlaylistSongs.Add(new PlaylistSong { PlaylistSongId = "ps-a", PlaylistId = playlist.PlaylistId, SongId = song.SongId });
        _database.Context.UserSongs.Add(new UserSong { UserId = ownerId, SongId = song.SongId, LastPlayed = DateTime.MinValue, Version = SongVersion, LikeStatus = LikeStatus.Like });
        await _database.Context.SaveChangesAsync();
        return song;
    }

    private static SongImport NewImport(string userId, string? playlistId = null, string? playlistName = null, bool exploratory = false, bool liked = false) => new()
    {
        SongImportId = Guid.NewGuid().ToString(),
        Name = "Everybody Wants You",
        ImportFolder = "folder",
        FileType = ".mp3",
        UserId = userId,
        ExternalSongId = "yt-1",
        PlaylistId = playlistId,
        TargetPlaylistName = playlistName,
        Exploratory = exploratory,
        MarkAsLiked = liked,
        LastUpdatedAt = DateTime.UtcNow,
    };

    private Task<SongImport> RunImportAsync(SongImport songImport, byte[] audio) =>
        SongImportHarness.RunImportAsync(_database, songImport, audio);

    private async Task<Result> LinkAsync(SongImport songImport, ILogger? logger = null)
    {
        using var context = _database.CreateContext();
        return await SongImportService.LinkDuplicateCoreAsync(context, "song-1", songImport, logger ?? NullLogger.Instance);
    }

    /// <summary>Keeps the warnings, to see a request the import couldn't complete reported.</summary>
    private sealed class WarningLog : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }

    private async Task<SongRequest> SeedRequestAsync(string id, string userId, SongRequestStatus status = SongRequestStatus.Downloading)
    {
        var request = new SongRequest
        {
            SongRequestId = id, UserId = userId, ExternalSongId = "yt-1", Title = "Everybody Wants You",
            TargetPlaylistName = SongRequestRules.PlaylistName(SongVersion), Status = status,
            CreatedAt = SongVersion, UpdatedAt = SongVersion,
        };
        _database.Context.SongRequests.Add(request);
        await _database.Context.SaveChangesAsync();
        return request;
    }

    private Task<SongRequest> ReadRequestAsync(string id) =>
        _database.CreateContext().SongRequests.AsNoTracking().SingleAsync(r => r.SongRequestId == id);

    private Task<Song> ReadSongAsync() => _database.CreateContext().Songs.AsNoTracking().SingleAsync(s => s.SongId == "song-1");

    private Task<Song> ReadSongByExternalIdAsync() => _database.CreateContext().Songs.AsNoTracking().SingleAsync(s => s.ExternalSongId == "yt-1");

    [Fact]
    public async Task ImportNext_DuplicateForAnotherUser_LinksTheExistingSongAndCompletesTheImport()
    {
        // Before the fix the import was dropped (and marked Failed) before either link was made, and SongId stayed null.
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);
        var playlistB = await SeedPlaylistAsync(userB.UserId, "B's mix");

        var import = await RunImportAsync(NewImport(userB.UserId, playlistId: playlistB.PlaylistId), AudioBytes);

        using var read = _database.CreateContext();
        var userSong = await read.UserSongs.AsNoTracking().SingleAsync(us => us.UserId == userB.UserId && us.SongId == "song-1");
        Assert.Equal(LikeStatus.Neutral, userSong.LikeStatus);
        Assert.True(userSong.Version > SongVersion);
        Assert.True(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == playlistB.PlaylistId && ps.SongId == "song-1"));
        Assert.True((await read.Playlists.AsNoTracking().SingleAsync(p => p.PlaylistId == playlistB.PlaylistId)).Version > SongVersion);

        Assert.Equal(SongImportState.Completed, import.State);
        Assert.Equal("song-1", import.SongId);

        // The existing song is untouched, and nothing was added for it twice.
        var song = await read.Songs.AsNoTracking().SingleAsync();
        Assert.False(song.Exploratory);
        Assert.True(song.MetadataLocked);
        Assert.Equal("gpt-5.6-terra", song.TagModel);
        Assert.Equal(SongVersion, song.Version);
        Assert.Equal(2, await read.UserSongs.CountAsync());
        Assert.Equal(2, await read.PlaylistSongs.CountAsync());
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_AuditionImportOfAKeptSong_DoesNotDemoteIt_AndCreatesItsAuditionPlaylist()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);

        var result = await LinkAsync(NewImport(userB.UserId, playlistName: "Audition · week 44", exploratory: true));

        Assert.True(result.IsOk, result.IsError ? result.GetError().Message : null);
        var song = await ReadSongAsync();
        Assert.False(song.Exploratory);
        Assert.Equal(SongVersion, song.Version);
        using var read = _database.CreateContext();
        var playlist = await read.Playlists.AsNoTracking().SingleAsync(p => p.UserId == userB.UserId && p.Name == "Audition · week 44");
        Assert.True(playlist.IsExploratory);
        Assert.True(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == playlist.PlaylistId && ps.SongId == "song-1"));
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == userB.UserId && us.SongId == "song-1"));
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_RepeatedDuplicate_LinksOnce_AndKeepsTheUsersOwnLikeStatus()
    {
        var userA = await SeedUserAsync("a");
        await SeedOwnedSongAsync(userA.UserId);
        _database.Context.UserSongs.Single(us => us.UserId == userA.UserId).LikeStatus = LikeStatus.Dislike;
        await _database.Context.SaveChangesAsync();

        // The owner's own re-import, liked on the source, into the playlist the song is already on.
        Assert.True((await LinkAsync(NewImport(userA.UserId, playlistId: "playlist-A's mix", liked: true))).IsOk);
        Assert.True((await LinkAsync(NewImport(userA.UserId, playlistId: "playlist-A's mix", liked: true))).IsOk);

        using var read = _database.CreateContext();
        Assert.Equal(LikeStatus.Dislike, (await read.UserSongs.AsNoTracking().SingleAsync()).LikeStatus);
        Assert.Equal(1, await read.PlaylistSongs.CountAsync());
        Assert.Equal(SongVersion, (await read.Playlists.AsNoTracking().SingleAsync()).Version);
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_LikedDuplicateOfAnAuditionSong_PromotesIt()
    {
        // A like keeps the song (Shuffull#38), so it can't stay purge-eligible as Exploratory.
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId, exploratory: true);

        Assert.True((await LinkAsync(NewImport(userB.UserId, liked: true))).IsOk);

        var song = await ReadSongAsync();
        Assert.False(song.Exploratory);
        Assert.True(song.Version > SongVersion);
        using var read = _database.CreateContext();
        var userSongB = await read.UserSongs.AsNoTracking().SingleAsync(us => us.UserId == userB.UserId);
        Assert.Equal(LikeStatus.Like, userSongB.LikeStatus);
        Assert.NotNull(userSongB.KeptAt); // a liked import is B's Keep (Shuffull#101)
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_NeutralAuditionDuplicateOfAnAuditionSong_LeavesItExploratory()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId, exploratory: true);

        Assert.True((await LinkAsync(NewImport(userB.UserId, exploratory: true))).IsOk);

        var song = await ReadSongAsync();
        Assert.True(song.Exploratory);
        Assert.Equal(SongVersion, song.Version);
        using var read = _database.CreateContext();
        Assert.Null((await read.UserSongs.AsNoTracking().SingleAsync(us => us.UserId == userB.UserId)).KeptAt);
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_RequestedDuplicateOfAnAuditionSong_LeavesItExploratory()
    {
        // A request is an audition, whatever the producer's flag says.
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId, exploratory: true);
        var request = await SeedRequestAsync("request-b", userB.UserId);
        var import = NewImport(userB.UserId, playlistName: request.TargetPlaylistName);
        import.SongRequestId = request.SongRequestId;

        Assert.True((await LinkAsync(import)).IsOk);

        Assert.True((await ReadSongAsync()).Exploratory);
        using var read = _database.CreateContext();
        Assert.Null((await read.UserSongs.AsNoTracking().SingleAsync(us => us.UserId == userB.UserId)).KeptAt);
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_NonAuditionDuplicateOfAnAuditionSong_PromotesIt()
    {
        // A Standard funnel source or a manual upload wants the song kept (YoutubeFunnel#90), even for a user who
        // already has it.
        var userA = await SeedUserAsync("a");
        await SeedOwnedSongAsync(userA.UserId, exploratory: true);

        Assert.True((await LinkAsync(NewImport(userA.UserId, playlistId: "playlist-A's mix"))).IsOk);

        var song = await ReadSongAsync();
        Assert.False(song.Exploratory);
        Assert.True(song.Version > SongVersion);
        // Nothing else moves: tags, the user's own like and the playlist stay as they were.
        Assert.Equal("gpt-5.6-terra", song.TagModel);
        using var read = _database.CreateContext();
        var userSong = await read.UserSongs.AsNoTracking().SingleAsync();
        Assert.Equal(LikeStatus.Like, userSong.LikeStatus);
        Assert.Equal(SongVersion, userSong.Version);
        Assert.Equal(SongVersion, (await read.Playlists.AsNoTracking().SingleAsync()).Version);
        // ...except the Keep's time on the importing user's existing UserSong (Shuffull#101).
        Assert.NotNull(userSong.KeptAt);
    }

    [Fact]
    public async Task ImportNext_BumpedStandardVideo_ReachesItsOwnUserInTheirPlaylist_QueuedForTagging()
    {
        // YoutubeFunnel#90: a request bumps a Standard-tier video off the main lane. The request lane imports it for
        // the requester (an audition, which creates the song), then for the video's own target with the main lane's
        // tier. That second import is a duplicate link, and it must leave the main lane's user with a kept song that
        // pending-tags hands out, not an untagged audition.
        var owner = await SeedUserAsync("owner");
        var requester = await SeedUserAsync("requester");
        var request = await SeedRequestAsync("request-r", requester.UserId);
        var requested = NewImport(requester.UserId, playlistName: request.TargetPlaylistName, exploratory: true);
        requested.SongRequestId = request.SongRequestId;
        await RunImportAsync(requested, AudioBytes);
        Assert.True((await ReadSongByExternalIdAsync()).Exploratory);

        var own = await RunImportAsync(NewImport(owner.UserId, playlistName: "Mix · week of 2026-11-02"), AudioBytes);

        Assert.Equal(SongImportState.Completed, own.State);
        var song = await ReadSongByExternalIdAsync();
        Assert.Equal(song.SongId, own.SongId);
        Assert.False(song.Exploratory);
        Assert.Null(song.TagModel);
        using var read = _database.CreateContext();
        var mix = await read.Playlists.AsNoTracking().SingleAsync(p => p.UserId == owner.UserId);
        Assert.Equal("Mix · week of 2026-11-02", mix.Name);
        Assert.False(mix.IsExploratory);
        Assert.True(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == mix.PlaylistId && ps.SongId == song.SongId));
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == owner.UserId && us.SongId == song.SongId));
        Assert.Equal(SongRequestStatus.Completed, (await ReadRequestAsync(request.SongRequestId)).Status);

        var strengths = new ModelStrengths(new Dictionary<string, int> { ["weak-model"] = 10, ["strong-model"] = 30 });
        var aiConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Tiers:Weak"] = "OpenAI",
            ["AI:Tiers:Strong"] = "OpenAI",
            ["AI:OpenAI:WeakModelName"] = "weak-model",
            ["AI:OpenAI:StrongModelName"] = "strong-model",
        }).Build();
        var pendingTags = new GetPendingTagSongsHandler(read, strengths, aiConfig, new RecordingHealthSignals(), TimeProvider.System);

        var pending = await pendingTags.Handle(new GetPendingTagSongsQuery(25, null, null), CancellationToken.None);
        Assert.Equal(song.SongId, Assert.Single(pending.Get().Songs).SongId);
    }

    [Fact]
    public async Task ImportNext_SameVideoNewAudioForAnotherUser_RefreshesInPlaceAndLinksTheSong()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId); // ExternalSongId "yt-1", hash of AudioBytes
        var playlistB = await SeedPlaylistAsync(userB.UserId, "B's mix");

        // Same video, re-converted audio: a different hash routes it through the in-place refresh.
        var import = await RunImportAsync(NewImport(userB.UserId, playlistId: playlistB.PlaylistId), Mp3Frames(fill: 7));

        using var read = _database.CreateContext();
        Assert.Equal(SongImportState.Completed, import.State);
        Assert.Equal("song-1", import.SongId);
        var song = await read.Songs.AsNoTracking().SingleAsync();
        Assert.NotEqual(AudioHash, song.FileHash);
        Assert.False(song.Exploratory);
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == userB.UserId && us.SongId == "song-1"));
        Assert.True(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == playlistB.PlaylistId && ps.SongId == "song-1"));
    }

    [Fact]
    public async Task ImportNext_CuratorReplacement_DoesNotLinkTheSongToTheImportingUser()
    {
        // A replacement request (ReplacesSongId set at intake) re-sources the song for everyone who has it; it
        // isn't an import FOR its user, so it adds nobody to the song.
        var userA = await SeedUserAsync("a");
        var curator = await SeedUserAsync("curator");
        await SeedOwnedSongAsync(userA.UserId);
        var curatorPlaylist = await SeedPlaylistAsync(curator.UserId, "Curator's mix");
        var replacement = NewImport(curator.UserId, playlistId: curatorPlaylist.PlaylistId);
        replacement.ReplacesSongId = "song-1";

        var import = await RunImportAsync(replacement, Mp3Frames(fill: 7));

        using var read = _database.CreateContext();
        Assert.Equal(SongImportState.Completed, import.State);
        Assert.Equal("song-1", import.SongId);
        Assert.False(await read.UserSongs.AnyAsync(us => us.UserId == curator.UserId));
        Assert.False(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == curatorPlaylist.PlaylistId));
    }

    [Fact]
    public async Task ImportNext_NewSong_RecordsItsSongIdOnTheImport()
    {
        var userB = await SeedUserAsync("b");

        var import = await RunImportAsync(NewImport(userB.UserId), AudioBytes);

        using var read = _database.CreateContext();
        Assert.Equal(SongImportState.Completed, import.State);
        var song = await read.Songs.AsNoTracking().SingleAsync();
        Assert.Equal(song.SongId, import.SongId);
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == userB.UserId && us.SongId == song.SongId));
    }

    [Fact]
    public async Task AuditionSongSharedByTwoUsers_EachMixDeleteDropsThatUsersLink_AndTheLastPurgesIt()
    {
        // Two users each got one song from an audition import, and neither kept it (MC2018/Shuffull#87). The first
        // delete can't purge it, since the other user still has it, so it drops the deleting user's own link. The
        // second delete then finds nobody holding it and purges the song.
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId, exploratory: true);
        using (var context = _database.CreateContext())
        {
            (await context.UserSongs.SingleAsync()).LikeStatus = LikeStatus.Neutral;
            (await context.Playlists.SingleAsync()).IsExploratory = true;
            await context.SaveChangesAsync();
        }
        Assert.True((await LinkAsync(NewImport(userB.UserId, playlistName: "B's audition", exploratory: true))).IsOk);
        var playlistB = await _database.CreateContext().Playlists.AsNoTracking().SingleAsync(p => p.UserId == userB.UserId);

        using (var context = _database.CreateContext())
        {
            var deleted = await new DeletePlaylistHandler(context).Handle(new DeletePlaylistCommand(userA.UserId, "playlist-A's mix"), CancellationToken.None);
            Assert.True(deleted.IsOk);
            Assert.Empty(deleted.Get().PurgedSongIds);
        }
        using (var read = _database.CreateContext())
        {
            Assert.True((await read.Songs.AsNoTracking().SingleAsync()).Exploratory);
            var holder = Assert.Single(await read.UserSongs.AsNoTracking().ToListAsync());
            Assert.Equal(userB.UserId, holder.UserId);
        }

        using (var context = _database.CreateContext())
        {
            var deleted = await new DeletePlaylistHandler(context).Handle(new DeletePlaylistCommand(userB.UserId, playlistB.PlaylistId), CancellationToken.None);
            Assert.True(deleted.IsOk);
            Assert.Equal(["song-1"], deleted.Get().PurgedSongIds);
        }
        using (var read = _database.CreateContext())
        {
            Assert.False(await read.Songs.AnyAsync());
            Assert.False(await read.UserSongs.AnyAsync());
        }
    }

    [Fact]
    public async Task AuditionSongAnotherUserKept_SurvivesTheMixDelete_InTheirLibrary()
    {
        // A kept the song B is auditioning: B's mix delete takes B's link only when the song is still un-kept, so here
        // the song and A's library entry both stay (MC2018/Shuffull#87).
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId, exploratory: true);
        using (var context = _database.CreateContext())
        {
            (await context.UserSongs.SingleAsync()).LikeStatus = LikeStatus.Neutral;
            (await context.Playlists.SingleAsync()).IsExploratory = true;
            await context.SaveChangesAsync();
        }
        Assert.True((await LinkAsync(NewImport(userB.UserId, playlistName: "B's audition", exploratory: true))).IsOk);
        var playlistB = await _database.CreateContext().Playlists.AsNoTracking().SingleAsync(p => p.UserId == userB.UserId);
        using (var context = _database.CreateContext())
        {
            // A's Keep, as AuditionPromotionService records it.
            (await context.Songs.SingleAsync()).Exploratory = false;
            await context.SaveChangesAsync();
        }

        using (var context = _database.CreateContext())
        {
            var deleted = await new DeletePlaylistHandler(context).Handle(new DeletePlaylistCommand(userB.UserId, playlistB.PlaylistId), CancellationToken.None);
            Assert.True(deleted.IsOk);
            Assert.Empty(deleted.Get().PurgedSongIds);
        }

        using var read = _database.CreateContext();
        Assert.True(await read.Songs.AnyAsync(s => s.SongId == "song-1"));
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == userA.UserId && us.SongId == "song-1"));
        Assert.True(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == "playlist-A's mix"));
    }

    [Fact]
    public async Task AuditionDuplicateOfAKeptSong_StaysInTheSecondUsersLibraryAfterTheirMixDelete()
    {
        // Pins today's behaviour (MC2018/Shuffull#87, still open): B's audition link to a song A already kept loses its
        // playlist but keeps its UserSong. Dropping it needs to know that B never kept the song, and nothing records
        // which user kept a song yet. The song itself is safe.
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);
        Assert.True((await LinkAsync(NewImport(userB.UserId, playlistName: "B's audition", exploratory: true))).IsOk);
        var playlistB = await _database.CreateContext().Playlists.AsNoTracking().SingleAsync(p => p.UserId == userB.UserId);

        using (var context = _database.CreateContext())
        {
            var deleted = await new DeletePlaylistHandler(context).Handle(new DeletePlaylistCommand(userB.UserId, playlistB.PlaylistId), CancellationToken.None);
            Assert.True(deleted.IsOk);
            Assert.Empty(deleted.Get().PurgedSongIds);
        }

        using var read = _database.CreateContext();
        Assert.True(await read.Songs.AnyAsync(s => s.SongId == "song-1"));
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == userB.UserId && us.SongId == "song-1"));
        Assert.False(await read.PlaylistSongs.AnyAsync(ps => ps.PlaylistId == playlistB.PlaylistId));
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_MissingSong_ReturnsError()
    {
        var userB = await SeedUserAsync("b");
        using var context = _database.CreateContext();

        var result = await SongImportService.LinkDuplicateCoreAsync(context, "gone", NewImport(userB.UserId), NullLogger.Instance);

        Assert.True(result.IsError);
        Assert.False(await _database.CreateContext().UserSongs.AnyAsync());
    }
    [Fact]
    public async Task LinkDuplicateCoreAsync_ForAnOpenSongRequest_CompletesIt_InAnAuditionPlaylist()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);
        var request = await SeedRequestAsync("request-b", userB.UserId);
        var log = new WarningLog();

        // Not marked exploratory by the producer: the request alone makes the weekly playlist an audition one.
        var import = NewImport(userB.UserId, playlistName: request.TargetPlaylistName);
        import.SongRequestId = request.SongRequestId;
        Assert.True((await LinkAsync(import, log)).IsOk);

        var done = await ReadRequestAsync(request.SongRequestId);
        Assert.Equal(SongRequestStatus.Completed, done.Status);
        Assert.Equal("song-1", done.SongId);
        using var read = _database.CreateContext();
        var playlist = await read.Playlists.AsNoTracking().SingleAsync(p => p.UserId == userB.UserId && p.Name == request.TargetPlaylistName);
        Assert.True(playlist.IsExploratory);
        Assert.Empty(log.Warnings);
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_WithAnotherUsersRequestId_LinksTheSong_LeavesTheRequest_AndWarns()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);
        var request = await SeedRequestAsync("request-a", userA.UserId);
        var log = new WarningLog();

        var import = NewImport(userB.UserId);
        import.SongRequestId = request.SongRequestId;
        Assert.True((await LinkAsync(import, log)).IsOk);

        var untouched = await ReadRequestAsync(request.SongRequestId);
        Assert.Equal(SongRequestStatus.Downloading, untouched.Status);
        Assert.Null(untouched.SongId);
        Assert.True(await _database.CreateContext().UserSongs.AnyAsync(us => us.UserId == userB.UserId && us.SongId == "song-1"));
        Assert.Contains("request-a", Assert.Single(log.Warnings));
    }

    [Fact]
    public async Task LinkDuplicateCoreAsync_ForACancelledRequest_LeavesItCancelled_WithoutAWarning()
    {
        var userA = await SeedUserAsync("a");
        await SeedOwnedSongAsync(userA.UserId);
        var userB = await SeedUserAsync("b");
        var request = await SeedRequestAsync("request-b", userB.UserId, SongRequestStatus.Cancelled);
        var log = new WarningLog();

        var import = NewImport(userB.UserId);
        import.SongRequestId = request.SongRequestId;
        Assert.True((await LinkAsync(import, log)).IsOk);

        Assert.Equal(SongRequestStatus.Cancelled, (await ReadRequestAsync(request.SongRequestId)).Status);
        Assert.Empty(log.Warnings);
    }

    /// <summary>A curator merged an earlier copy ("song-loser", from <c>yt-loser</c>) into song-1 (Shuffull#142).</summary>
    private async Task SeedMergedLoserAsync(string loserHash)
    {
        _database.Context.SongMerges.Add(new SongMerge
        {
            LoserSongId = "song-loser", SurvivorSongId = "song-1", LoserExternalSongId = "yt-loser", LoserFileHash = loserHash,
            MergedByUserId = "curator", MergedAt = SongVersion, Version = SongVersion,
        });
        await _database.Context.SaveChangesAsync();
    }

    [Fact]
    public async Task ImportNext_ReimportOfAMergedAwayVideo_LinksTheSurvivor_InsteadOfBringingTheDuplicateBack()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);
        await SeedMergedLoserAsync(loserHash: "old-loser-hash");
        var reimport = NewImport(userB.UserId);
        reimport.ExternalSongId = "yt-loser";

        // Different audio from both copies: only the merge record ties it to song-1.
        var import = await RunImportAsync(reimport, Mp3Frames(fill: 9));

        using var read = _database.CreateContext();
        Assert.Equal(SongImportState.Completed, import.State);
        Assert.Equal("song-1", import.SongId);
        var song = await read.Songs.AsNoTracking().SingleAsync();
        Assert.Equal(AudioHash, song.FileHash);
        Assert.True(await read.UserSongs.AnyAsync(us => us.UserId == userB.UserId && us.SongId == "song-1"));
    }

    [Fact]
    public async Task ImportNext_ReuploadOfAMergedAwayFile_LinksTheSurvivor()
    {
        var userA = await SeedUserAsync("a");
        var userB = await SeedUserAsync("b");
        await SeedOwnedSongAsync(userA.UserId);
        var loserAudio = Mp3Frames(fill: 9);
        await SeedMergedLoserAsync(loserHash: Hasher.ShaHash(loserAudio).Substring(0, 32));
        var reupload = NewImport(userB.UserId);
        reupload.ExternalSongId = null;

        var import = await RunImportAsync(reupload, loserAudio);

        using var read = _database.CreateContext();
        Assert.Equal(SongImportState.Completed, import.State);
        Assert.Equal("song-1", import.SongId);
        Assert.Equal(1, await read.Songs.CountAsync());
    }

    [Fact]
    public async Task ImportNext_ReplacementOfAMergedAwaySong_ReplacesTheSurvivor()
    {
        // The producer was re-sourcing song-loser when a curator merged it into song-1; the merge moved the request.
        var userA = await SeedUserAsync("a");
        var curator = await SeedUserAsync("curator");
        await SeedOwnedSongAsync(userA.UserId);
        await SeedMergedLoserAsync(loserHash: "old-loser-hash");
        var replacement = NewImport(curator.UserId);
        replacement.ExternalSongId = "yt-new";
        replacement.ReplacesSongId = "song-loser";

        var import = await RunImportAsync(replacement, Mp3Frames(fill: 7));

        using var read = _database.CreateContext();
        Assert.Equal(SongImportState.Completed, import.State);
        Assert.Equal("song-1", import.SongId);
        var song = await read.Songs.AsNoTracking().SingleAsync();
        Assert.NotEqual(AudioHash, song.FileHash);
    }
}
