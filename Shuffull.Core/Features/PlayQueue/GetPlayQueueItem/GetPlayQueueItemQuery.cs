using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueItem;

/// <summary>
/// One item of a shuffled play queue over the caller's whole library (<paramref name="PlaylistId"/> null) or one of
/// their playlists, with a signed link a speaker can stream it from (Shuffull#157, for the Alexa skill).
///
/// <para>The queue is stateless: <paramref name="Seed"/> fixes the order (<see cref="Tools.SeededShuffle"/>), so the
/// caller keeps only (playlist, seed, position) and asks for position + 1 to skip, position - 1 to go back. It never
/// ends; each pass over the songs is a new shuffle. Songs the caller disliked are left out: a dislike means "never play
/// again". Adding or removing songs reshuffles from then on, which is fine for a shuffle.</para>
/// </summary>
public record GetPlayQueueItemQuery(string UserId, string? PlaylistId, long Seed, long Position)
    : IRequest<Result<PlayQueueItem>>;

/// <param name="SourceName">The playlist's name, or null for the whole library.</param>
/// <param name="Count">How many songs one pass of the queue holds.</param>
/// <param name="AlbumArtUrl">Null when the song has no album art.</param>
/// <param name="StreamUrl">Plays without sign-in until <paramref name="StreamExpiresAt"/>.</param>
public record PlayQueueItem(
    string? PlaylistId,
    string? SourceName,
    long Seed,
    long Position,
    int Count,
    string SongId,
    string Name,
    IReadOnlyList<string> Artists,
    string? AlbumArtUrl,
    string StreamUrl,
    DateTime StreamExpiresAt);
