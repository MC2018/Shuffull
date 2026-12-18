using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueItem;

/// <summary>
/// Reads the source's song ids, picks the one at the asked position and signs a link to it. Read only: playing through
/// the queue records no listen and moves no <c>LastPlayed</c>, so nothing syncs back to the app.
/// </summary>
public class GetPlayQueueItemHandler(ShuffullContext context, IStreamLinks streamLinks, ISongMediaSizes mediaSizes)
    : IRequestHandler<GetPlayQueueItemQuery, Result<PlayQueueItem>>
{
    public async Task<Result<PlayQueueItem>> Handle(GetPlayQueueItemQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var disliked = context.UserSongs
                .Where(us => us.UserId == request.UserId && us.LikeStatus == LikeStatus.Dislike)
                .Select(us => us.SongId);

            string? sourceName = null;
            List<string> songIds;
            if (request.PlaylistId is null)
            {
                songIds = await context.UserSongs
                    .AsNoTracking()
                    .Where(us => us.UserId == request.UserId && us.LikeStatus != LikeStatus.Dislike)
                    .Select(us => us.SongId)
                    .ToListAsync(cancellationToken);
            }
            else
            {
                // Someone else's playlist answers exactly like a missing one, so ids can't be probed.
                sourceName = await context.Playlists
                    .AsNoTracking()
                    .Where(p => p.PlaylistId == request.PlaylistId && p.UserId == request.UserId)
                    .Select(p => p.Name)
                    .FirstOrDefaultAsync(cancellationToken);
                if (sourceName is null)
                {
                    return Result.Error<PlayQueueItem>(ResultErrors.NotFound("Playlist not found."));
                }

                songIds = await context.PlaylistSongs
                    .AsNoTracking()
                    .Where(ps => ps.PlaylistId == request.PlaylistId && !disliked.Contains(ps.SongId))
                    .Select(ps => ps.SongId)
                    .Distinct()
                    .ToListAsync(cancellationToken);
            }

            if (songIds.Count == 0)
            {
                return Result.Error<PlayQueueItem>(ResultErrors.NotFound(
                    request.PlaylistId is null ? "Your library has no songs to play." : "That playlist has no songs to play."));
            }

            var songId = SeededShuffle.ItemAt(songIds, request.Seed, request.Position);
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
                // Only a song deleted between the two reads gets here; the next position will be another song.
                return Result.Error<PlayQueueItem>(ResultErrors.NotFound("That song was just removed. Skip to the next one."));
            }

            var link = streamLinks.ForSong(song.SongId);
            var artBytes = mediaSizes.GetSongMediaSize(song.FileHash, song.FileExtension)?.ArtBytes ?? 0;

            return Result.Ok(new PlayQueueItem(
                request.PlaylistId,
                sourceName,
                request.Seed,
                request.Position,
                songIds.Count,
                song.SongId,
                song.Name,
                song.Artists.Order(StringComparer.Ordinal).ToList(),
                artBytes > 0 ? streamLinks.AlbumArtUrl(song.FileHash) : null,
                link.Url,
                link.ExpiresAt));
        }
        catch (Exception ex)
        {
            return Result.Error<PlayQueueItem>(ResultErrors.FromException(ex, $"Could not load the play queue. {ex.Message}"));
        }
    }
}
