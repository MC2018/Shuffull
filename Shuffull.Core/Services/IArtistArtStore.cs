using Nut.Results;

namespace Shuffull.Core.Services;

/// <summary>
/// Stores an artist photo the producer uploaded (shuffull-workspace#183). Lives in Core as an abstraction so the
/// upload handler doesn't know how the host decodes images or where it keeps them; the host's implementation
/// re-encodes the photo the way album art is, and writes it where <c>/artistart</c> serves from.
/// </summary>
public interface IArtistArtStore
{
    /// <summary>
    /// Re-encodes <paramref name="imageBytes"/> and stores it, returning the stored file's hash: the photo is then
    /// served at <c>/artistart/{hash}.jpg</c>. Bytes no codec can read are an <see cref="Errors.ErrorKind.Invalid"/>
    /// error, so the producer learns its upload was bad rather than retrying it.
    /// </summary>
    Task<Result<string>> SaveAsync(byte[] imageBytes, CancellationToken cancellationToken = default);
}
