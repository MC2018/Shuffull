using Microsoft.EntityFrameworkCore;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Persistence;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Features.PlayQueue;

/// <summary>
/// What a scoped shuffle draws from: the app's <c>SongFilters</c> as a playlist's Play button or a Genre Jam sets
/// them. <see cref="Whitelists"/> artist ids are the server's, not the app's (see <see cref="AppArtistIds"/>).
/// <see cref="LanguagesOnly"/> is the jam's flag of that name: the whitelisted languages are the only ones a song may have.
/// </summary>
public record ShuffleScope(GenreJamFilters Whitelists, GenreJamFilters Blacklists, int? HeavinessMin, int? HeavinessMax,
    bool LanguagesOnly = false)
{
    public static ShuffleScope Playlist(string playlistId) =>
        new(GenreJamFilters.Empty with { PlaylistIds = [playlistId] }, GenreJamFilters.Empty, null, null);

    /// <summary>
    /// The app's <c>hasAnyFilter()</c> with local-only always off: a scope with none plays the library.
    /// <see cref="LanguagesOnly"/> isn't counted: it only narrows a language whitelist, which already counts.
    /// </summary>
    public bool HasAnyFilter => AnySet(Whitelists) || AnySet(Blacklists) || HeavinessMin != null || HeavinessMax != null;

    internal static bool AnySet(GenreJamFilters filters) => filters.AllLists().Any(list => list.Count > 0);
}

/// <summary>
/// The app's shuffle pool on the server (Shuffull#157). <see cref="PoolAsync"/> is ShuffullApp's <c>getFilteredSong</c>
/// and <see cref="RandomLibrarySongAsync"/> its <c>getRandomSongId</c>, so a speaker the server drives picks from the
/// same songs, in the same order, as the app would. Change one, change both.
///
/// <para>The app runs these over its local copy, which holds every song on the server (<c>/songs/changed</c> isn't
/// per user) and only the user's own playlists and play records. So the songs here are all songs, and playlists and
/// <c>LastPlayed</c> are the caller's own.</para>
/// </summary>
public static class ShufflePool
{
    /// <summary>The app's <c>LIMIT 500</c>: the pool is the 500 least recently played songs in scope.</summary>
    public const int PoolLimit = 500;

    /// <summary>The app's <c>LIBRARY_PICK_ATTEMPTS</c>: how often a library pick re-rolls a song already lined up.</summary>
    public const int LibraryPickAttempts = 3;

    /// <summary>
    /// A song with the caller's play record. A class with init properties, not a positional record, so EF can keep
    /// composing queries over it.
    /// </summary>
    public sealed class Row
    {
        public required Song Song { get; init; }
        public DateTime? LastPlayed { get; init; }
    }

    /// <summary>
    /// The songs in scope, least recently played first: never-played (no row, or the seed's <see cref="DateTime.MinValue"/>)
    /// ahead of everything, as SQLite's <c>ORDER BY last_played ASC</c> puts them in the app. Ties go by song id.
    /// </summary>
    public static IQueryable<ShuffleCandidate> Candidates(ShuffullContext context, string userId, ShuffleScope scope)
        => InScope(context, userId, scope)
            .OrderBy(r => r.LastPlayed ?? DateTime.MinValue)
            .ThenBy(r => r.Song.SongId)
            .Select(r => new ShuffleCandidate(r.Song.SongId, r.LastPlayed));

    /// <summary>The songs a scope admits, with the caller's play record, in no order.</summary>
    public static IQueryable<Row> InScope(ShuffullContext context, string userId, ShuffleScope scope)
    {
        var rows = Visible(context, userId);

        var white = scope.Whitelists.Normalized();
        if (ShuffleScope.AnySet(white))
        {
            var artists = white.ArtistIds!;
            var playlists = white.PlaylistIds!;
            if (artists.Count > 0 || playlists.Count > 0)
            {
                rows = rows.Where(r => r.Song.SongArtists.Any(sa => artists.Contains(sa.ArtistId))
                    || r.Song.PlaylistSongs.Any(ps => ps.Playlist.UserId == userId && playlists.Contains(ps.PlaylistId)));
            }

            foreach (var tags in new[] { white.GenreIds!, white.TimePeriodIds!, white.LanguageIds!, white.MoodIds!, white.ThemeIds! })
            {
                if (tags.Count > 0)
                {
                    rows = rows.Where(r => r.Song.SongTags.Any(st => tags.Contains(st.TagId)));
                }
            }

            // "Only these languages" (Shuffull#160): on top of having one of them, the song has no other language tag.
            // Checked against every language tag, not a list of excluded ones, so a language first tagged after the jam
            // was saved stays out too.
            var languages = white.LanguageIds!;
            if (scope.LanguagesOnly && languages.Count > 0)
            {
                rows = rows.Where(r => !r.Song.SongTags.Any(st => st.Tag.Type == TagType.Language && !languages.Contains(st.TagId)));
            }
        }

        var black = scope.Blacklists.Normalized();
        if (ShuffleScope.AnySet(black))
        {
            var artists = black.ArtistIds!;
            var playlists = black.PlaylistIds!;
            var tags = black.GenreIds!.Concat(black.TimePeriodIds!).Concat(black.LanguageIds!)
                .Concat(black.MoodIds!).Concat(black.ThemeIds!).ToList();
            rows = rows.Where(r => !(r.Song.SongArtists.Any(sa => artists.Contains(sa.ArtistId))
                || r.Song.PlaylistSongs.Any(ps => ps.Playlist.UserId == userId && playlists.Contains(ps.PlaylistId))
                || r.Song.SongTags.Any(st => tags.Contains(st.TagId))));
        }

        // Once a bound is set, an unknown heaviness is a non-match, not a free pass (the app's ShuffullApp#185 fix).
        if (scope.HeavinessMin is { } min)
        {
            rows = rows.Where(r => r.Song.Heaviness != null && r.Song.Heaviness >= min);
        }
        if (scope.HeavinessMax is { } max)
        {
            rows = rows.Where(r => r.Song.Heaviness != null && r.Song.Heaviness <= max);
        }

        // Audition songs play only where a playlist scopes them in.
        if (white.PlaylistIds!.Count == 0)
        {
            rows = rows.Where(r => !r.Song.Exploratory);
        }

        return rows;
    }

    /// <summary>The scoped pool the window picks from: the first <see cref="PoolLimit"/> of <see cref="Candidates"/>.</summary>
    public static Task<List<ShuffleCandidate>> PoolAsync(ShuffullContext context, string userId, ShuffleScope scope,
        CancellationToken cancellationToken)
        => Candidates(context, userId, scope).Take(PoolLimit).ToListAsync(cancellationToken);

    /// <summary>
    /// One song of the whole library, uniformly at random, re-rolled up to <see cref="LibraryPickAttempts"/> times
    /// while it is one of <paramref name="avoid"/>. Null for an empty library.
    ///
    /// <para>The app's <c>getRandomSongId</c> leaves out only songs hidden as duplicates. This also leaves out the
    /// caller's dislikes and audition songs, as every scoped pool does: a speaker has no skip-and-dislike button at hand,
    /// so it shouldn't play a song the user said never to play again, nor an untried audition outside its mix.</para>
    /// </summary>
    public static async Task<string?> RandomLibrarySongAsync(ShuffullContext context, string userId,
        IReadOnlyCollection<string> avoid, Func<double> random, CancellationToken cancellationToken)
    {
        var library = Library(context, userId).Select(r => r.Song.SongId).OrderBy(id => id);
        var count = await library.CountAsync(cancellationToken);
        if (count == 0)
        {
            return null;
        }

        string? songId = null;
        for (var attempt = 0; attempt < LibraryPickAttempts; attempt++)
        {
            var index = Math.Min(count - 1, (int)Math.Floor(count * random()));
            songId = await library.Skip(index).FirstOrDefaultAsync(cancellationToken);
            if (songId == null || !avoid.Contains(songId))
            {
                break;
            }
        }

        return songId;
    }

    /// <summary>The library in <see cref="RandomLibrarySongAsync"/>'s sense, with the caller's play record, in no order.</summary>
    public static IQueryable<Row> Library(ShuffullContext context, string userId)
        => Visible(context, userId).Where(r => !r.Song.Exploratory);

    /// <summary>
    /// Every song with the caller's play record joined on, less their dislikes (never play again) and the songs they hid
    /// as a duplicate or an unwanted version (ShuffullApp#219). The app applies both to every pool.
    /// </summary>
    private static IQueryable<Row> Visible(ShuffullContext context, string userId) =>
        from song in context.Songs.AsNoTracking()
        join userSong in context.UserSongs.Where(us => us.UserId == userId) on song.SongId equals userSong.SongId into mine
        from userSong in mine.DefaultIfEmpty()
        where userSong == null || userSong.LikeStatus != LikeStatus.Dislike
        where !context.SongDuplicateReports.Any(r => r.ReporterUserId == userId && r.HiddenSongId == song.SongId
            && (r.Status == SongDuplicateReportStatus.Pending || r.Status == SongDuplicateReportStatus.NotDuplicate
                || r.Status == SongDuplicateReportStatus.KeptBoth))
        select new Row { Song = song, LastPlayed = userSong == null ? null : userSong.LastPlayed };
}
