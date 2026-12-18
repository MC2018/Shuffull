namespace Shuffull.Api.Commands.PlayQueue.PickNextSong;

/// <param name="Source"><c>library</c>, <c>playlist:{id}</c>, <c>jam:{id}</c> or <c>song:{id}</c>.</param>
/// <param name="AfterSongId">The song playing now; null to start the queue.</param>
public record NextSongRequest(string? Source, string? AfterSongId);
