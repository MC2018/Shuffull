using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.Artists.GetPendingArtistImages;

/// <summary>
/// Builds the producer's photo work list. An artist is pending while it has no photo, its next attempt is due, and at
/// least one of its songs is kept (not an audition): an audition is disposable, so its artist waits until the user
/// keeps one of their songs.
///
/// <para>Not read-only: each artist handed out sits out a lease (<see cref="LeaseFor"/>) that doubles with every hand-out
/// the producer never reports on (it crashed, a source was down, its upload was refused), from
/// <see cref="FirstLease"/> up to <see cref="MaxLease"/>. So an artist that keeps failing drops from every cycle to
/// once a day, behind the ones that haven't failed. Any report resets the count, and a "none found" sets the long
/// backoff (SetArtistImageHandler). Calling the endpoint by hand leases those artists too. Version is untouched: this
/// is queue state, not a change clients need.</para>
/// </summary>
public class GetPendingArtistImagesHandler(ShuffullContext context, TimeProvider timeProvider)
    : IRequestHandler<GetPendingArtistImagesQuery, Result<PendingArtistImagesResponse>>
{
    private const int DefaultLimit = 25;
    /// <summary>The largest page the queue hands out.</summary>
    public const int MaxLimit = 100;
    /// <summary>How many of an artist's songs come with it, for the producer's wrong-person check.</summary>
    public const int MaxSongsPerArtist = 50;
    /// <summary>How long an artist sits out after its first hand-out with no report.</summary>
    public static readonly TimeSpan FirstLease = TimeSpan.FromHours(1);
    /// <summary>The longest an artist sits out between unreported hand-outs.</summary>
    public static readonly TimeSpan MaxLease = TimeSpan.FromDays(1);

    public async Task<Result<PendingArtistImagesResponse>> Handle(GetPendingArtistImagesQuery request, CancellationToken cancellationToken)
    {
        var limit = request.Limit <= 0 ? DefaultLimit : Math.Min(request.Limit, MaxLimit);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var pending = context.Artists
            .Where(a => a.ImageHash == null)
            .Where(a => a.SongArtists.Any(sa => !sa.Song.Exploratory));

        // The whole outstanding backlog, including artists still backing off.
        var remaining = await pending.CountAsync(cancellationToken);

        // Never-searched artists first, and among those the ones never handed out without a report, then the ones with
        // the most kept songs: those are the faces the user sees most in the Artists list. Id last, so the order is
        // stable.
        var rows = await pending
            .Where(a => a.NextImageAttemptAt == null || a.NextImageAttemptAt <= now)
            .OrderBy(a => a.ImageAttempts)
            .ThenBy(a => a.ImageHandOuts)
            .ThenByDescending(a => a.SongArtists.Count(sa => !sa.Song.Exploratory))
            .ThenBy(a => a.ArtistId)
            .Take(limit)
            .Select(a => new
            {
                a.ArtistId,
                a.Name,
                a.ImageHandOuts,
                // Kept songs first: they are what the user actually listens to.
                Songs = a.SongArtists
                    .OrderBy(sa => sa.Song.Exploratory)
                    .ThenBy(sa => sa.Song.Name)
                    .ThenBy(sa => sa.SongId)
                    .Take(MaxSongsPerArtist)
                    .Select(sa => new PendingArtistImageSong(sa.SongId, sa.Song.Name, sa.Song.ExternalSongId))
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        foreach (var batch in rows.GroupBy(r => r.ImageHandOuts + 1))
        {
            var ids = batch.Select(r => r.ArtistId).ToList();
            var handOuts = batch.Key;
            var leaseEnds = now + LeaseFor(handOuts);
            // Only rows still due: a report that landed since the read keeps what it set.
            await context.Artists
                .Where(a => ids.Contains(a.ArtistId))
                .Where(a => a.NextImageAttemptAt == null || a.NextImageAttemptAt <= now)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(a => a.ImageHandOuts, handOuts)
                    .SetProperty(a => a.NextImageAttemptAt, leaseEnds), cancellationToken);
        }

        var artists = rows.Select(r => new PendingArtistImage(r.ArtistId, r.Name, r.Songs)).ToList();
        return Result.Ok(new PendingArtistImagesResponse(artists, remaining));
    }

    /// <summary>How long an artist sits out after its <paramref name="handOuts"/>th hand-out with no report.</summary>
    public static TimeSpan LeaseFor(int handOuts)
    {
        // 2^10 hours is far past the cap, and keeps the multiply inside TimeSpan's range.
        var lease = FirstLease * Math.Pow(2, Math.Clamp(handOuts - 1, 0, 10));
        return lease < MaxLease ? lease : MaxLease;
    }
}
