using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueSong;

/// <summary>
/// A song already in the queue again, with a fresh signed link: what a speaker asks for when it resumes an item
/// whose link has expired (Shuffull#157). Not a new play, so it moves no <c>LastPlayed</c>. A 404 for a song that is
/// gone or that the caller can't play.
/// </summary>
public record GetPlayQueueSongQuery(string UserId, string Source, string SongId) : IRequest<Result<PlayQueueItem>>;
