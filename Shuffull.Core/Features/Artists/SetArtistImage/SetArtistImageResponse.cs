namespace Shuffull.Core.Features.Artists.SetArtistImage;

/// <summary>
/// What the report did. <see cref="Outcome"/> is <c>stored</c> (the photo is now <see cref="ImageHash"/>),
/// <c>noneFound</c> (backed off until <see cref="NextAttemptAt"/>), or <c>kept</c> (a "none found" for an artist that
/// already has a photo, which is left as it is).
/// </summary>
public record SetArtistImageResponse(string ArtistId, string Outcome, string? ImageHash, DateTime? NextAttemptAt)
{
    public const string Stored = "stored";
    public const string NoneFoundOutcome = "noneFound";
    public const string Kept = "kept";
}
