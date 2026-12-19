using Shuffull.Core.Models.Database;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Tests.Features.Artists;

/// <summary>Seeds artists linked to kept or audition songs.</summary>
internal static class ArtistTestData
{
    public static readonly DateTime OldVersion = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static Artist AddArtist(this ShuffullContext context, string id, string? imageHash = null,
        int attempts = 0, DateTime? nextAttempt = null, DateTime? version = null, int handOuts = 0)
    {
        var artist = new Artist
        {
            ArtistId = id,
            Name = $"Artist {id}",
            ImageHash = imageHash,
            ImageAttempts = attempts,
            ImageHandOuts = handOuts,
            NextImageAttemptAt = nextAttempt,
            Version = version ?? OldVersion,
        };
        context.Artists.Add(artist);
        return artist;
    }

    public static Song AddSong(this ShuffullContext context, string id, bool exploratory = false, string? externalId = null,
        params string[] artistIds)
    {
        var song = new Song
        {
            SongId = id,
            Name = $"Song {id}",
            FileExtension = ".mp3",
            FileHash = $"hash-{id}",
            ExternalSongId = externalId,
            Exploratory = exploratory,
            Version = OldVersion,
        };
        context.Songs.Add(song);
        foreach (var artistId in artistIds)
        {
            context.SongArtists.Add(new SongArtist { SongId = id, ArtistId = artistId });
        }
        return song;
    }
}
