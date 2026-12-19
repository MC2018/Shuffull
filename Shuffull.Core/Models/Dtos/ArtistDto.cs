using Shuffull.Core.Models.Database;

namespace Shuffull.Core.Models.Dtos;

/// <summary>
/// An artist as the app's artist sync sees it (shuffull-workspace#183). The app keys its local artists by name, so it
/// matches these by <see cref="Name"/>. <see cref="ImageHash"/> is the photo at <c>/artistart/{imageHash}.jpg</c>, or
/// null when there is none yet.
/// </summary>
public record ArtistDto(string ArtistId, string Name, string? ImageHash, DateTime Version)
{
    public static ArtistDto Create(Artist artist) => new(artist.ArtistId, artist.Name, artist.ImageHash, artist.Version);
}
