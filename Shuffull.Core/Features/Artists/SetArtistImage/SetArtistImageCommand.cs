using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.Artists.SetArtistImage;

/// <summary>
/// The producer's report on one artist from the photo queue (shuffull-workspace#183): either a photo
/// (<paramref name="Image"/>), or <paramref name="NoneFound"/>, which backs the artist off. Exactly one of the two.
/// </summary>
/// <param name="Source">Where the photo came from ("ytmusic", "spotify", "wikidata"); for "none found", the sources
/// searched.</param>
public record SetArtistImageCommand(string ArtistId, string Source, bool NoneFound, byte[]? Image)
    : IRequest<Result<SetArtistImageResponse>>;
