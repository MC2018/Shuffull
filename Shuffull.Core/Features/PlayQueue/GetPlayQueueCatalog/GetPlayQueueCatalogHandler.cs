using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueCatalog;

public class GetPlayQueueCatalogHandler(ShuffullContext context)
    : IRequestHandler<GetPlayQueueCatalogQuery, Result<PlayQueueCatalog>>
{
    public async Task<Result<PlayQueueCatalog>> Handle(GetPlayQueueCatalogQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var userId = request.UserId;
            var playlists = await context.Playlists.AsNoTracking()
                .Where(p => p.UserId == userId)
                .OrderBy(p => p.PlaylistId)
                .Select(p => new PlayQueueCatalogPlaylist(p.PlaylistId, p.Name, p.Version, p.IsExploratory))
                .ToListAsync(cancellationToken);

            var jams = await context.GenreJams.AsNoTracking()
                .Where(j => j.UserId == userId)
                .OrderBy(j => j.GenreJamId)
                .Select(j => new PlayQueueCatalogGenreJam(j.GenreJamId, j.Name, j.Version))
                .ToListAsync(cancellationToken);

            var songs = await ShufflePool.Library(context, userId)
                .OrderBy(r => r.Song.SongId)
                .Select(r => new
                {
                    r.Song.SongId,
                    r.Song.Name,
                    r.Song.Version,
                    Artists = r.Song.SongArtists.Select(sa => sa.Artist.Name).ToList(),
                    LikeStatus = r.Song.UserSongs.Where(us => us.UserId == userId).Select(us => us.LikeStatus).FirstOrDefault(),
                })
                .ToListAsync(cancellationToken);

            return Result.Ok(new PlayQueueCatalog(playlists, jams, songs
                .Select(s => new PlayQueueCatalogSong(s.SongId, s.Name, s.Artists, s.Version, s.LikeStatus))
                .ToList()));
        }
        catch (Exception ex)
        {
            return Result.Error<PlayQueueCatalog>(ResultErrors.FromException(ex, $"Could not read the catalog. {ex.Message}"));
        }
    }
}
