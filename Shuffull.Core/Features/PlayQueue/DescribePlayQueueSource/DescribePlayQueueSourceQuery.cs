using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.PlayQueue.DescribePlayQueueSource;

/// <summary>
/// What a source is called and whether it has anything to play, without picking or counting a play: what the Alexa
/// skill asks when it matches "play X" to a source, before playback starts (Shuffull#157). A 404 for a source that is
/// missing, someone else's or empty.
/// </summary>
public record DescribePlayQueueSourceQuery(string UserId, string Source) : IRequest<Result<PlayQueueSourceInfo>>;

/// <param name="Name">The playlist's, jam's or song's name; null for the library.</param>
/// <param name="AlbumArtUrl">A song source's album art, if it has any; null for every other source.</param>
public record PlayQueueSourceInfo(string Source, string? Name, string? AlbumArtUrl);
