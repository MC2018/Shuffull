using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;

namespace Shuffull.Core.Features.PlayQueue.GetPreviousSong;

public class GetPreviousSongHandler(ShuffullContext context, IStreamLinks streamLinks, ISongMediaSizes mediaSizes)
    : IRequestHandler<GetPreviousSongQuery, Result<PlayQueueItem>>
{
    public async Task<Result<PlayQueueItem>> Handle(GetPreviousSongQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var resolved = await PlayQueueSource.ResolveAsync(context, request.UserId, request.Source, cancellationToken);
            if (resolved.IsError)
            {
                return Result.Error<PlayQueueItem>(resolved.GetError());
            }
            var source = resolved.Get();

            var current = await context.UserSongs.AsNoTracking()
                .Where(us => us.UserId == request.UserId && us.SongId == request.SongId)
                .Select(us => (DateTime?)us.LastPlayed)
                .FirstOrDefaultAsync(cancellationToken);

            string? songId = null;
            if (current is { } before)
            {
                var rows = source.Scope is null
                    ? ShufflePool.Library(context, request.UserId)
                    : ShufflePool.InScope(context, request.UserId, source.Scope);
                songId = await rows
                    .Where(r => r.LastPlayed != null && r.LastPlayed > DateTime.UnixEpoch && r.LastPlayed < before
                        && r.Song.SongId != request.SongId)
                    .OrderByDescending(r => r.LastPlayed)
                    .ThenByDescending(r => r.Song.SongId)
                    .Select(r => r.Song.SongId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            return songId is null
                ? Result.Error<PlayQueueItem>(ResultErrors.NotFound("Nothing played before this song."))
                : await PlayQueueItems.LoadAsync(context, streamLinks, mediaSizes, source, songId, cancellationToken);
        }
        catch (Exception ex)
        {
            return Result.Error<PlayQueueItem>(ResultErrors.FromException(ex, $"Could not find the previous song. {ex.Message}"));
        }
    }
}
