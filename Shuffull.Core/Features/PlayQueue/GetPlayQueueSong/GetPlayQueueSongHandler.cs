using MediatR;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueSong;

public class GetPlayQueueSongHandler(ShuffullContext context, IStreamLinks streamLinks, ISongMediaSizes mediaSizes)
    : IRequestHandler<GetPlayQueueSongQuery, Result<PlayQueueItem>>
{
    public async Task<Result<PlayQueueItem>> Handle(GetPlayQueueSongQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var resolved = await PlayQueueSource.ResolveAsync(context, request.UserId, request.Source, cancellationToken);
            if (resolved.IsError)
            {
                return Result.Error<PlayQueueItem>(resolved.GetError());
            }

            return await PlayQueueSource.CanPlayAsync(context, request.UserId, request.SongId, cancellationToken)
                ? await PlayQueueItems.LoadAsync(context, streamLinks, mediaSizes, resolved.Get(), request.SongId, cancellationToken)
                : Result.Error<PlayQueueItem>(ResultErrors.NotFound("Song not found."));
        }
        catch (Exception ex)
        {
            return Result.Error<PlayQueueItem>(ResultErrors.FromException(ex, $"Could not load the song. {ex.Message}"));
        }
    }
}
