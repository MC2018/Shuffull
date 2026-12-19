using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Shuffull.Core.Models.Database
{
    [Index(nameof(Name))]
    [Index(nameof(Version))]
    public class Artist
    {
        /// <summary>The longest <see cref="ImageSource"/> stored.</summary>
        public const int MaxImageSourceLength = 64;

        [Key]
        public string ArtistId { get; set; }
        [Required]
        public string Name { get; set; }

        // The artist's photo, served at /artistart/<ImageHash>.jpg (shuffull-workspace#183). The hash is the SHA-256 of
        // the stored JPEG, so a new photo gets a new URL and a device's cached copy can't go stale. Null until the
        // producer finds one; there is no fallback image server-side (the app shows a mosaic of album covers).
        [MaxLength(64)]
        public string? ImageHash { get; set; }
        // Where the photo came from ("ytmusic", "spotify", "wikidata"), or, while ImageHash is null, the sources the
        // producer last searched without finding one.
        [MaxLength(MaxImageSourceLength)]
        public string? ImageSource { get; set; }

        // Backoff for the producer's photo queue (GetPendingArtistImages). ImageAttempts counts "none found" reports
        // since the last photo, and the queue skips the artist until NextImageAttemptAt. ImageHandOuts counts hand-outs
        // since the last report: each one pushes NextImageAttemptAt out twice as far (up to a day), so an artist the
        // producer never reports on can't hold the head of the queue. None of these touch Version: clients don't
        // sync them.
        public int ImageAttempts { get; set; }
        public int ImageHandOuts { get; set; }
        public DateTime? NextImageAttemptAt { get; set; }

        // Last-modified timestamp: the cursor of the app's artist sync (GET /api/v1/artists/changed). Bumped when the
        // photo changes. Initialised here so every place that creates an artist (imports, song edits) stamps one.
        public DateTime Version { get; set; } = DateTime.UtcNow;

        public ICollection<SongArtist> SongArtists { get; set; }
    }
}
