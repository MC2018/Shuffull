namespace Shuffull.Api.Commands.Artists.SetArtistImage;

/// <summary>
/// The multipart <c>details</c> part of <c>PUT /api/v1/artists/{artistId}/image</c>, read with Newtonsoft as the song
/// import's is. <see cref="Source"/> names where the photo came from, or the sources searched when
/// <see cref="NoneFound"/> is true. A photo goes in the <c>image</c> part; send it or <c>noneFound: true</c>, not both.
/// </summary>
public record SetArtistImageDetails(string? Source, bool NoneFound = false);
