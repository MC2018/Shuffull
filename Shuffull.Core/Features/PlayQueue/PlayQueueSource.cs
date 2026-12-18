using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Features.PlayQueue;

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

                var whitelists = jam.Whitelists.Normalized();
                var blacklists = jam.Blacklists.Normalized();
                var byAppId = whitelists.ArtistIds!.Count == 0 && blacklists.ArtistIds!.Count == 0
                    ? null
                    : await ServerArtistIdsByAppIdAsync(context, cancellationToken);
                var scope = new ShuffleScope(
                    WithServerArtistIds(whitelists, byAppId),
                    WithServerArtistIds(blacklists, byAppId),
                    jam.HeavinessMin,
                    jam.HeavinessMax,
                    jam.LanguagesOnly);
                return Result.Ok(new PlayQueueSource(source, jam.Name, scope.HasAnyFilter ? scope : null, null));

            case "song":
                return await CanPlayAsync(context, userId, id, cancellationToken)
                    ? Result.Ok(new PlayQueueSource(source, null, null, id))
                    : Result.Error<PlayQueueSource>(ResultErrors.NotFound("Song not found."));

            default:
                // The validators accept only IsWellFormed sources, so this is a kind added to Kinds and not here.
                return Result.Error<PlayQueueSource>($"Unknown source kind '{kind}'.");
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
    /// Every server artist id under the app's id for it (<see cref="AppArtistIds"/>). The app id is a hash of the name,
    /// so it can't be matched in SQL: this reads the artist table once per call, for both of a jam's filter lists. It
    /// isn't cached, so a newly added artist matches at once; the read is one small table per song handed out.
    /// </summary>
    private static async Task<ILookup<string, string>> ServerArtistIdsByAppIdAsync(ShuffullContext context,
        CancellationToken cancellationToken)
    {
        var artists = await context.Artists.AsNoTracking().Select(a => new { a.ArtistId, a.Name }).ToListAsync(cancellationToken);
        return artists.ToLookup(a => AppArtistIds.For(a.Name), a => a.ArtistId);
    }

    /// <summary>
    /// The jam's filters with the app's artist ids swapped for the server's. An app id no server artist hashes to is
    /// kept as it is, so it still matches nothing rather than emptying the filter.
    /// </summary>
    private static GenreJamFilters WithServerArtistIds(GenreJamFilters filters, ILookup<string, string>? byAppId)
    {
        if (byAppId is null || filters.ArtistIds!.Count == 0)
        {
            return filters;
        }

        var serverIds = filters.ArtistIds!
            .SelectMany(appId => byAppId.Contains(appId) ? byAppId[appId] : [appId])
            .Distinct()
            .ToList();
        return filters with { ArtistIds = serverIds };
    }
}
