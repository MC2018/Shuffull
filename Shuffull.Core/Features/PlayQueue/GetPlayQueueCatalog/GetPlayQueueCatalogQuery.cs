using MediatR;
using Nut.Results;
using Shuffull.Core.Models.Enums;

namespace Shuffull.Core.Features.PlayQueue.GetPlayQueueCatalog;

/// <summary>
/// Everything the Alexa skill's catalogs name (ShuffullAlexa): the caller's playlists and Genre Jams, and every song the
/// library shuffle can play. Alexa matches spoken names against those catalogs, so the skill's catalog sync job reads
/// this with its play-scoped token (Shuffull#162) and uploads what changed. Counts no play.
/// </summary>
public record GetPlayQueueCatalogQuery(string UserId) : IRequest<Result<PlayQueueCatalog>>;

/// <param name="Songs">
/// <see cref="ShufflePool.Library"/>: no audition songs, none the caller disliked and none they hid as a duplicate,
/// ordered by id.
/// </param>
public record PlayQueueCatalog(
    IReadOnlyList<PlayQueueCatalogPlaylist> Playlists,
    IReadOnlyList<PlayQueueCatalogGenreJam> GenreJams,
    IReadOnlyList<PlayQueueCatalogSong> Songs);

/// <param name="IsExploratory">An audition mix. They expire and are named after dates, so the skill leaves them out
/// unless asked.</param>
public record PlayQueueCatalogPlaylist(string PlaylistId, string Name, DateTime Version, bool IsExploratory);

public record PlayQueueCatalogGenreJam(string GenreJamId, string Name, DateTime Version);

/// <param name="LikeStatus">The caller's; <see cref="LikeStatus.Neutral"/> for a song they never rated or played.
/// Never <see cref="LikeStatus.Dislike"/>, since dislikes aren't in the library.</param>
public record PlayQueueCatalogSong(string SongId, string Name, IReadOnlyList<string> Artists, DateTime Version,
    LikeStatus LikeStatus);
