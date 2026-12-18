using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;

namespace Shuffull.Core.Features.PlayQueue;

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
