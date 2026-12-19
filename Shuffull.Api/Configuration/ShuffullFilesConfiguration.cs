using System.Text.Json.Serialization;

namespace Shuffull.Api.Configuration
{
    public class ShuffullFilesConfiguration
    {
        [JsonIgnore]
        public const string FilesConfigurationSection = "Shuffull:Files";
        public string MusicRootDirectory { get; set; } = string.Empty;
        public string SongImportDirectory { get; set; } = string.Empty;
        public string ExternalSongImportDirectory { get; set; } = string.Empty;
        public string ManualSongImportDirectory { get; set; } = string.Empty;
        public string FailedImportDirectory { get; set; } = string.Empty;
        public string SavedAiResponsesDirectory { get; set; } = string.Empty;
        public string GenresFile { get; set; } = string.Empty;
        public string AlbumArtDirectory { get; set; } = string.Empty;

        /// <summary>
        /// Where artist photos are kept, served at <c>/artistart</c> (shuffull-workspace#183). Optional: left blank it is
        /// an <c>artists</c> folder inside <see cref="AlbumArtDirectory"/>. In prod each data folder is its own bind
        /// mount, so a new sibling folder would sit in the container's own layer and vanish on the next deploy; inside
        /// the album art mount it persists with no compose change. Use <see cref="ResolvedArtistArtDirectory"/>.
        /// </summary>
        public string ArtistArtDirectory { get; set; } = string.Empty;

        [JsonIgnore]
        public string ResolvedArtistArtDirectory => string.IsNullOrWhiteSpace(ArtistArtDirectory)
            ? Path.Combine(AlbumArtDirectory, "artists")
            : ArtistArtDirectory;
    }
}
