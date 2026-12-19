using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.Artists.GetPendingArtistImages;

/// <summary>
/// Producer-facing work list: artists that still need a photo (shuffull-workspace#183). Like the tagging queue, there
/// is no queue table: an artist qualifies purely from its own columns (no <c>ImageHash</c>, its next attempt due) and
/// from having a song someone kept, so a lost run simply matches again later and nothing can be dropped.
/// </summary>
/// <param name="Limit">How many artists to hand out; 0 or less means the default, and it is capped.</param>
public record GetPendingArtistImagesQuery(int Limit) : IRequest<Result<PendingArtistImagesResponse>>;

/// <summary>
/// One artist to find a photo for. <see cref="Songs"/> are some of the artist's songs in the library, so the producer
/// can check a candidate photo's source lists one of them before trusting it: two artists can share a name.
/// </summary>
public record PendingArtistImage(string ArtistId, string Name, IReadOnlyList<PendingArtistImageSong> Songs);

/// <param name="ExternalSongId">The source YouTube video id, when the song came from the funnel; null for a manual upload.</param>
public record PendingArtistImageSong(string SongId, string Name, string? ExternalSongId);

/// <summary><see cref="Remaining"/> counts every artist still without a photo, including those backing off.</summary>
public record PendingArtistImagesResponse(IReadOnlyList<PendingArtistImage> Artists, int Remaining);
