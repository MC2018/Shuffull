namespace Shuffull.Core.Services;

/// <summary>
/// Makes the public URLs a speaker fetches a song with (Shuffull#157). An Echo fetches audio with no Authorization
/// header, so the stream URL carries its own short-lived signature instead: anyone holding it can play that one song
/// until it expires, and nothing else. The host owns the key, the public address and the lifetime.
/// </summary>
public interface IStreamLinks
{
    /// <summary>A signed URL that serves <paramref name="songId"/>'s audio until <see cref="StreamLink.ExpiresAt"/>.</summary>
    StreamLink ForSong(string songId);

    /// <summary>The public URL of the song's album art (served without sign-in, like the app's).</summary>
    string AlbumArtUrl(string fileHash);
}

public record StreamLink(string Url, DateTime ExpiresAt);
