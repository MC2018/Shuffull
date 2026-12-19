using Shuffull.Core.Models.Dtos;

namespace Shuffull.Core.Features.Artists.GetArtistsChanged;

/// <summary>
/// One page of artists, ordered by Version then ArtistId. <see cref="EndOfList"/> is false when more remain: ask again
/// with the last artist's exact <c>version</c> and <c>artistId</c>.
/// </summary>
public record GetArtistsChangedResponse(IReadOnlyList<ArtistDto> Artists, bool EndOfList);
