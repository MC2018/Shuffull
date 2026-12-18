using MediatR;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Features.UserSongs.UpdateSongsLastPlayed;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;
using Shuffull.Core.Tools;

namespace Shuffull.Core.Features.PlayQueue.PickNextSong;

public class PickNextSongHandler(
    ShuffullContext context,
    IStreamLinks streamLinks,
    ISongMediaSizes mediaSizes,
    IShuffleRandom random,
    TimeProvider clock,
    IRequestHandler<UpdateSongsLastPlayedCommand, Result<UpdateSongsLastPlayedResponse>> stampLastPlayed)
    : IRequestHandler<PickNextSongCommand, Result<PlayQueueItem>>
{
    public async Task<Result<PlayQueueItem>> Handle(PickNextSongCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var resolved = await PlayQueueSource.ResolveAsync(context, request.UserId, request.Source, cancellationToken);
            if (resolved.IsError)
            {
                return Result.Error<PlayQueueItem>(resolved.GetError());
            }
            var source = resolved.Get();
            var now = clock.GetUtcNow().UtcDateTime;
            IReadOnlyList<string> played = request.AfterSongId is null ? [] : [request.AfterSongId];

            string? songId;
            if (source.FirstSongId is not null && request.AfterSongId is null)
            {
                songId = source.FirstSongId;
            }
            else if (source.Scope is not null)
            {
                var pool = await ShufflePool.PoolAsync(context, request.UserId, source.Scope, cancellationToken);
                songId = ShuffleWindow.SelectNext(ShuffleWindow.AsIfJustPlayed(pool, played, now), random.Next);
            }
            else
            {
                songId = await ShufflePool.RandomLibrarySongAsync(context, request.UserId, played, random.Next, cancellationToken);
            }

            if (songId is null)
            {
                return Result.Error<PlayQueueItem>(ResultErrors.NotFound(source.Scope is null
                    ? "Your library has no songs to play."
                    : $"{source.Name} has no songs to play."));
            }

            var stamped = await stampLastPlayed.Handle(
                new UpdateSongsLastPlayedCommand(request.UserId, [new SongLastPlayed(songId, now)]), cancellationToken);
            if (stamped.IsError)
            {
                return Result.Error<PlayQueueItem>(stamped.GetError());
            }

            return await PlayQueueItems.LoadAsync(context, streamLinks, mediaSizes, source, songId, cancellationToken);
        }
        catch (Exception ex)
        {
            return Result.Error<PlayQueueItem>(ResultErrors.FromException(ex, $"Could not pick the next song. {ex.Message}"));
        }
    }
}
