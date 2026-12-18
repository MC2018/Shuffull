namespace Shuffull.Core.Features.PlayQueue;

/// <summary>
/// One song of a play queue, with a signed link a speaker can stream it from (Shuffull#157, for the Alexa skill).
/// </summary>
/// <param name="Source">The queue's source, as asked: <c>library</c>, <c>playlist:{id}</c>, <c>jam:{id}</c>
/// or <c>song:{id}</c>.</param>
/// <param name="SourceName">The playlist's or jam's name; null for the library or a song.</param>
/// <param name="AlbumArtUrl">Null when the song has no album art.</param>
/// <param name="StreamUrl">Plays without sign-in until <paramref name="StreamExpiresAt"/>.</param>
public record PlayQueueItem(
    string Source,
    string? SourceName,
    string SongId,
    string Name,
    IReadOnlyList<string> Artists,
    string? AlbumArtUrl,
    string StreamUrl,
    DateTime StreamExpiresAt);
