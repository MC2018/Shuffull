using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Features.PlayQueue;

/// <summary>
/// One song of a play queue, with a signed link a speaker can stream it from (Shuffull#157, for the Alexa skill).
/// </summary>
/// <param name="Source">The queue's source, as asked: <c>library</c>, <c>playlist:&lt;id&gt;</c>, <c>jam:&lt;id&gt;</c>
/// or <c>song:&lt;id&gt;</c>.</param>
/// <param name="SourceName">The playlist's or jam's name; null for the library or a song.</param>
/// <param name="AlbumArtUrl">Null when the song has no album art.</param>
/// <param name="StreamUrl">Plays without sign-in until <paramref name="StreamExpiresAt"/>.</param>
public record PlayQueueItem(
    string Source,
    string? SourceName,
    string SongId,
    string Name,
    IReadOnlyList<string> Artists,
    string? AlbumArtUrl,
    string StreamUrl,
    DateTime StreamExpiresAt);

/// <summary>
/// A queue's source, checked against the caller. <see cref="Scope"/> is null when the queue shuffles the whole library:
/// <c>library</c>, a jam with no filters (the app plays one as the library too), and a song once it has played.
/// <see cref="FirstSongId"/> is the song a <c>song:</c> queue opens with.
/// </summary>
public sealed record PlayQueueSource(string Source, string? Name, ShuffleScope? Scope, string? FirstSongId)
{
    public const string Library = "library";

    private static readonly string[] Kinds = ["playlist", "jam", "song"];

    /// <summary>Whether <paramref name="source"/> is <c>library</c> or <c>kind:id</c> with a known kind and an id.</summary>
    public static bool IsWellFormed(string? source)
    {
        if (source == Library)
        {
            return true;
        }

        var colon = source?.IndexOf(':') ?? -1;
        return colon > 0 && colon < source!.Length - 1 && Kinds.Contains(source[..colon]);
    }

    /// <summary>
    /// Reads the source for <paramref name="userId"/>. A playlist or jam that is missing or someone else's, and a song
    /// that is missing or that the caller can't play, are all the same 404, so ids can't be probed.
    /// </summary>
    public static async Task<Result<PlayQueueSource>> ResolveAsync(ShuffullContext context, string userId, string source,
        CancellationToken cancellationToken)
    {
        if (source == Library)
        {
            return Result.Ok(new PlayQueueSource(source, null, null, null));
        }

        var colon = source.IndexOf(':');
        var kind = source[..colon];
        var id = source[(colon + 1)..];
        switch (kind)
        {
            case "playlist":
                var playlistName = await context.Playlists.AsNoTracking()
                    .Where(p => p.PlaylistId == id && p.UserId == userId)
                    .Select(p => p.Name)
                    .FirstOrDefaultAsync(cancellationToken);
                return playlistName is null
                    ? Result.Error<PlayQueueSource>(ResultErrors.NotFound("Playlist not found."))
                    : Result.Ok(new PlayQueueSource(source, playlistName, ShuffleScope.Playlist(id), null));

            case "jam":
                var jam = await context.GenreJams.AsNoTracking()
                    .FirstOrDefaultAsync(j => j.GenreJamId == id && j.UserId == userId, cancellationToken);
                if (jam is null)
                {
                    return Result.Error<PlayQueueSource>(ResultErrors.NotFound("Genre Jam not found."));
                }

                var scope = new ShuffleScope(
                    await WithServerArtistIdsAsync(context, jam.Whitelists.Normalized(), cancellationToken),
                    await WithServerArtistIdsAsync(context, jam.Blacklists.Normalized(), cancellationToken),
                    jam.HeavinessMin,
                    jam.HeavinessMax);
                return Result.Ok(new PlayQueueSource(source, jam.Name, scope.HasAnyFilter ? scope : null, null));

            default:
                return await CanPlayAsync(context, userId, id, cancellationToken)
                    ? Result.Ok(new PlayQueueSource(source, null, null, id))
                    : Result.Error<PlayQueueSource>(ResultErrors.NotFound("Song not found."));
        }
    }

    /// <summary>
    /// Whether the caller may play this song on its own: it exists, and it is not an audition song that is on none of
    /// their playlists (the same rule a first play follows, <c>SongsAUserCanStartPlayingSpec</c>).
    /// </summary>
    public static Task<bool> CanPlayAsync(ShuffullContext context, string userId, string songId,
        CancellationToken cancellationToken)
        => context.Songs.AsNoTracking().AnyAsync(s => s.SongId == songId
            && (!s.Exploratory || s.PlaylistSongs.Any(ps => ps.Playlist.UserId == userId)), cancellationToken);

    /// <summary>
    /// The jam's filters with the app's artist ids swapped for the server's (<see cref="AppArtistIds"/>). An app id no
    /// server artist hashes to is kept as it is, so it still matches nothing rather than emptying the filter.
    /// </summary>
    private static async Task<GenreJamFilters> WithServerArtistIdsAsync(ShuffullContext context, GenreJamFilters filters,
        CancellationToken cancellationToken)
    {
        if (filters.ArtistIds!.Count == 0)
        {
            return filters;
        }

        var artists = await context.Artists.AsNoTracking().Select(a => new { a.ArtistId, a.Name }).ToListAsync(cancellationToken);
        var byAppId = artists.ToLookup(a => AppArtistIds.For(a.Name), a => a.ArtistId);
        var serverIds = filters.ArtistIds!
            .SelectMany(appId => byAppId.Contains(appId) ? byAppId[appId] : [appId])
            .Distinct()
            .ToList();
        return filters with { ArtistIds = serverIds };
    }
}

/// <summary>Builds a <see cref="PlayQueueItem"/>: the song's name, artists and art, and a fresh signed link.</summary>
public static class PlayQueueItems
{
    public static async Task<Result<PlayQueueItem>> LoadAsync(ShuffullContext context, IStreamLinks streamLinks,
        ISongMediaSizes mediaSizes, PlayQueueSource source, string songId, CancellationToken cancellationToken)
    {
        var song = await context.Songs
            .AsNoTracking()
            .Where(s => s.SongId == songId)
            .Select(s => new
            {
                s.SongId,
                s.Name,
                s.FileHash,
                s.FileExtension,
                Artists = s.SongArtists.Select(sa => sa.Artist.Name).ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (song is null)
        {
            return Result.Error<PlayQueueItem>(ResultErrors.NotFound("That song was just removed. Skip to the next one."));
        }

        var link = streamLinks.ForSong(song.SongId);
        var artBytes = mediaSizes.GetSongMediaSize(song.FileHash, song.FileExtension)?.ArtBytes ?? 0;

        return Result.Ok(new PlayQueueItem(
            source.Source,
            source.Name,
            song.SongId,
            song.Name,
            song.Artists.Order(StringComparer.Ordinal).ToList(),
            artBytes > 0 ? streamLinks.AlbumArtUrl(song.FileHash) : null,
            link.Url,
            link.ExpiresAt));
    }
}
