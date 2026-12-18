using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.PlayQueue.GetPreviousSong;

/// <summary>
/// The song the caller played before <paramref name="SongId"/> in this queue's scope: the one with the latest
/// <c>LastPlayed</c> earlier than its own (Shuffull#157). The queue keeps no list, so play history is the list. Going
/// back is not a new play and moves no <c>LastPlayed</c>. A 404 when there is nothing earlier.
/// </summary>
public record GetPreviousSongQuery(string UserId, string Source, string SongId) : IRequest<Result<PlayQueueItem>>;
