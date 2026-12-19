using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services;

namespace Shuffull.Core.Features.Artists.SetArtistImage;

/// <summary>
/// Stores the producer's report on an artist. A photo is re-encoded and written to disk first, then the row points at
/// it and its <c>Version</c> moves, so the app's artist sync picks it up and the row never names a file that isn't
/// there. A "none found" counts an attempt and backs the artist off: <see cref="FirstBackoff"/> after the first,
/// <see cref="LaterBackoff"/> after every later one. It leaves <c>Version</c> alone, since clients see no change.
///
/// <para>A photo replaces any photo the artist already has. The old file stays on disk: files are named by content, so
/// another artist could be showing the same one.</para>
///
/// <para>No catch: a database fault stays a 500, which the producer retries, like the other producer handlers.</para>
/// </summary>
public class SetArtistImageHandler(ShuffullContext context, IArtistArtStore artStore, TimeProvider timeProvider)
    : IRequestHandler<SetArtistImageCommand, Result<SetArtistImageResponse>>
{
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromDays(7);
    public static readonly TimeSpan LaterBackoff = TimeSpan.FromDays(30);

    public async Task<Result<SetArtistImageResponse>> Handle(SetArtistImageCommand request, CancellationToken cancellationToken)
    {
        var artist = await context.Artists.FirstOrDefaultAsync(a => a.ArtistId == request.ArtistId, cancellationToken);
        if (artist is null)
        {
            return Result.Error<SetArtistImageResponse>(ResultErrors.NotFound($"No artist '{request.ArtistId}'."));
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var source = request.Source.Trim();

        if (request.NoneFound)
        {
            if (artist.ImageHash != null)
            {
                return Result.Ok(new SetArtistImageResponse(artist.ArtistId, SetArtistImageResponse.Kept, artist.ImageHash, null));
            }

            artist.ImageAttempts++;
            artist.ImageHandOuts = 0;
            artist.NextImageAttemptAt = now + Backoff(artist.ImageAttempts);
            artist.ImageSource = source;
            await context.SaveChangesAsync(cancellationToken);
            return Result.Ok(new SetArtistImageResponse(
                artist.ArtistId, SetArtistImageResponse.NoneFound, null, artist.NextImageAttemptAt));
        }

        // The validator demands an image when NoneFound is false; this guards a caller that skips the pipeline.
        if (request.Image is not { Length: > 0 } image)
        {
            return Result.Error<SetArtistImageResponse>(new KindedError(ErrorKind.Invalid, "Send an image or noneFound."));
        }

        var saved = await artStore.SaveAsync(image, cancellationToken);
        if (saved.IsError)
        {
            return Result.Error<SetArtistImageResponse>(saved.GetError());
        }

        artist.ImageHash = saved.Get();
        artist.ImageSource = source;
        artist.ImageAttempts = 0;
        artist.ImageHandOuts = 0;
        artist.NextImageAttemptAt = null;
        // Drives the app's artist sync.
        artist.Version = now;
        await context.SaveChangesAsync(cancellationToken);

        return Result.Ok(new SetArtistImageResponse(artist.ArtistId, SetArtistImageResponse.Stored, artist.ImageHash, null));
    }

    /// <summary>How long an artist sits out after its <paramref name="attempts"/>th "none found".</summary>
    public static TimeSpan Backoff(int attempts) => attempts <= 1 ? FirstBackoff : LaterBackoff;
}
