using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.PlayQueue.PickNextSong;

/// <summary>
/// The next song of a queue, picked by the app's shuffle rules (Shuffull#157). <paramref name="AfterSongId"/> is the
/// song playing now, null when the queue starts.
///
/// <list type="bullet">
/// <item><c>playlist:</c> and <c>jam:</c> pick from the scoped pool, as the app's <c>pickShuffleSong</c> does: the 500
/// least recently played songs in scope, then the never-played window or the least recently played 30%.</item>
/// <item><c>library</c> (and a jam with no filters) picks any song at random, re-rolling up to three times to avoid the
/// one playing now.</item>
/// <item><c>song:</c> opens with that song, then carries on as the library.</item>
/// </list>
///
/// <para>The pick is a play: it moves the song's <c>LastPlayed</c> to now, as the app does when a song starts. That is
/// what keeps the next pick off it, and it syncs to the app like a play there. No listen is recorded.</para>
/// </summary>
public record PickNextSongCommand(string UserId, string Source, string? AfterSongId) : IRequest<Result<PlayQueueItem>>;
