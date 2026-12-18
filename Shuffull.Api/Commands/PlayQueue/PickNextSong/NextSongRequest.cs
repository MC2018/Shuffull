namespace Shuffull.Api.Commands.PlayQueue.PickNextSong;

/// <param name="Source"><c>library</c>, <c>playlist:&lt;id&gt;</c>, <c>jam:&lt;id&gt;</c> or <c>song:&lt;id&gt;</c>.</param>
/// <param name="AfterSongId">The song playing now; null to start the queue.</param>
public record NextSongRequest(string? Source, string? AfterSongId);
