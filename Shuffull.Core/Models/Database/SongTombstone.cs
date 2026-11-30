using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace Shuffull.Core.Models.Database;

/// <summary>
/// The record left behind when a song row is purged: an un-kept audition song when its exploratory playlist is
/// deleted, or the losing copy when a curator merges two copies of a song (Shuffull#142, see <see cref="SongMerge"/>).
/// Written in the same transaction as the delete, so a purge is never silent.
/// <para>
/// It does three jobs. First, it holds the media back: the purge does not delete the audio/album-art file. A sweep
/// deletes it only after <see cref="MediaGracePeriod"/>, and only when no live song shares
/// <see cref="FileHash"/>. That leaves time to recover a wrong purge from the file and these columns (on
/// 2026-08-22, 34 kept songs had their media hard-deleted on the spot). Second, it is the deletion signal for
/// clients, which otherwise only ever see songs being added. Third, it is the user's record of what they deleted:
/// <c>GET /api/v1/songs/deleted</c> lists their tombstones so a regretted delete can be looked up again
/// (ShuffullApp#59). Rows are never removed, only their media.
/// </para>
/// </summary>
[Index(nameof(DeletedAt))]
[Index(nameof(FileHash))]
// GET /songs/deleted: the caller's tombstones, keyset-paged newest first on (DeletedAt, SongId). This index narrows a
// page's read to the caller's rows at or older than the cursor's DeletedAt (see GetDeletedSongsHandler), instead of the
// whole table. Postgres may still read all of those rows and sort them rather than stop at the page size.
[Index(nameof(DeletedByUserId), nameof(DeletedAt), nameof(SongId))]
public class SongTombstone
{
    /// <summary>How long a purged song's media is kept before the sweep may delete it.</summary>
    public static readonly TimeSpan MediaGracePeriod = TimeSpan.FromDays(7);

    /// <summary>After this many failed deletes the sweep abandons the media, leaving the file on disk.</summary>
    public const int MaxMediaDeleteAttempts = 10;

    [Key]
    public string SongId { get; set; }
    [Required]
    public string Name { get; set; } = string.Empty;
    public string? ExternalSongId { get; set; }
    [Required]
    public string FileHash { get; set; } = string.Empty;
    [Required]
    public string FileExtension { get; set; } = string.Empty;
    /// <summary>The user whose action caused the purge (for a merge, the curator).</summary>
    [Required]
    public string DeletedByUserId { get; set; }
    /// <summary>
    /// The song's artists at purge time, joined with ", ". Null on rows written before it was recorded, and on a merge's
    /// tombstone (that song lives on as the survivor, so the deleted-songs list leaves it out).
    /// </summary>
    public string? ArtistNames { get; set; }
    /// <summary>The audition playlist whose deletion purged it. Null for a merge.</summary>
    public string? PlaylistId { get; set; }
    /// <summary>
    /// That playlist's name at purge time. The playlist row is deleted in the same transaction, so this is the only
    /// place it survives. Null on rows written before it was recorded, and for a merge.
    /// </summary>
    public string? PlaylistName { get; set; }
    [Required]
    public DateTime DeletedAt { get; set; }
    /// <summary>When the media sweep handled this row; null while it is still inside the grace window.</summary>
    public DateTime? MediaSweptAt { get; set; }
    /// <summary>
    /// Whether that sweep deleted the files. False after a sweep means the file was left in place: a live song or
    /// a newer tombstone shares the hash, or the delete kept failing and was abandoned.
    /// </summary>
    public bool MediaDeleted { get; set; }
    /// <summary>
    /// How many sweep passes failed to delete the media. Failed rows are retried behind fresh ones, and abandoned
    /// once this reaches <see cref="MaxMediaDeleteAttempts"/>.
    /// </summary>
    public int MediaSweepFailures { get; set; }
}
