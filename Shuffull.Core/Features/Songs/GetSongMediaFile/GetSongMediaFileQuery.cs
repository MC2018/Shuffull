using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.Songs.GetSongMediaFile;

/// <summary>
/// The name of one song's stored audio file, for the signed stream route (Shuffull#157). No user check: the caller has
/// already proved its right to this one song (a valid stream-link signature). NotFound when the song is gone or has no
/// file.
/// </summary>
public record GetSongMediaFileQuery(string SongId) : IRequest<Result<SongMediaFile>>;

/// <summary>The audio is stored as <c>{FileHash}{FileExtension}</c>; the host knows the folder.</summary>
public record SongMediaFile(string FileHash, string FileExtension);
