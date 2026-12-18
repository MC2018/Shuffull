using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;

namespace Shuffull.Core.Features.PlayQueue.DescribePlayQueueSource;

public class DescribePlayQueueSourceHandler(ShuffullContext context, IStreamLinks streamLinks, ISongMediaSizes mediaSizes)
    : IRequestHandler<DescribePlayQueueSourceQuery, Result<PlayQueueSourceInfo>>
{
    public async Task<Result<PlayQueueSourceInfo>> Handle(DescribePlayQueueSourceQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var resolved = await PlayQueueSource.ResolveAsync(context, request.UserId, request.Source, cancellationToken);
            if (resolved.IsError)
            {
                return Result.Error<PlayQueueSourceInfo>(resolved.GetError());
            }
            var source = resolved.Get();

            if (source.FirstSongId is { } songId)
            {
                // ResolveAsync already checked the caller may play it.
                var song = await context.Songs.AsNoTracking()
                    .Where(s => s.SongId == songId)
                    .Select(s => new { s.Name, s.FileHash, s.FileExtension })
                    .FirstAsync(cancellationToken);
                var artBytes = mediaSizes.GetSongMediaSize(song.FileHash, song.FileExtension)?.ArtBytes ?? 0;
                return Result.Ok(new PlayQueueSourceInfo(source.Source, song.Name,
                    artBytes > 0 ? streamLinks.AlbumArtUrl(song.FileHash) : null));
            }

            var rows = source.Scope is null
                ? ShufflePool.Library(context, request.UserId)
                : ShufflePool.InScope(context, request.UserId, source.Scope);
            return await rows.AnyAsync(cancellationToken)
                ? Result.Ok(new PlayQueueSourceInfo(source.Source, source.Name, null))
                : Result.Error<PlayQueueSourceInfo>(ResultErrors.NotFound(source.Scope is null
                    ? "Your library has no songs to play."
                    : $"{source.Name} has no songs to play."));
        }
        catch (Exception ex)
        {
            return Result.Error<PlayQueueSourceInfo>(ResultErrors.FromException(ex, $"Could not read that source. {ex.Message}"));
        }
    }
}
