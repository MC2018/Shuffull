using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.Songs.GetSongMediaFile;

public class GetSongMediaFileHandler(ShuffullContext context) : IRequestHandler<GetSongMediaFileQuery, Result<SongMediaFile>>
{
    public async Task<Result<SongMediaFile>> Handle(GetSongMediaFileQuery request, CancellationToken cancellationToken)
    {
        try
        {
            var file = await context.Songs
                .AsNoTracking()
                .Where(s => s.SongId == request.SongId)
                .Select(s => new SongMediaFile(s.FileHash, s.FileExtension))
                .FirstOrDefaultAsync(cancellationToken);

            return file is null || string.IsNullOrEmpty(file.FileHash)
                ? Result.Error<SongMediaFile>(ResultErrors.NotFound("Song not found."))
                : Result.Ok(file);
        }
        catch (Exception ex)
        {
            return Result.Error<SongMediaFile>(ResultErrors.FromException(ex, $"Could not look up the song's file. {ex.Message}"));
        }
    }
}
