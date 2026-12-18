namespace Shuffull.Core.Tools;

/// <summary>A song the shuffle may pick, and when the user last played it (null: no play record at all).</summary>
public record ShuffleCandidate(string SongId, DateTime? LastPlayed);

/// <summary>
/// The app's rule for which song of a scoped pool plays next, ported line for line from ShuffullApp's
/// <c>app/tools/shuffle.ts</c> so a player the server drives (the Alexa skill, Shuffull#157) shuffles exactly as the
/// app does. Change one, change both.
///
/// <para>The pool arrives ordered least recently played first (<see cref="Features.PlayQueue.ShufflePool"/>), so the
/// song that just played is at the very end. The pick comes from a window off the front: the never-played songs if
/// there are any, otherwise the least recently played 30%. The window never reaches the tail once anything has played,
/// which is what stops a song repeating itself.</para>
/// </summary>
public static class ShuffleWindow
{
    /// <summary>Fraction of the pool considered once everything has been played at least once.</summary>
    public const double LeastRecentlyPlayedFraction = 0.3;

    /// <summary>
    /// "Never played" as the app defines it: no play record, or one at or before 1970. The server seeds a UserSong
    /// with <see cref="DateTime.MinValue"/>, which the app reads as a negative epoch, so <c>&lt;= 0</c>, not null-ness,
    /// is what separates never from ever.
    /// </summary>
    public static bool HasBeenPlayed(ShuffleCandidate candidate) =>
        candidate.LastPlayed is { } lastPlayed && lastPlayed > DateTime.UnixEpoch;

    /// <summary>
    /// How many songs off the front of the pool the pick may come from. At least 1, so any pool yields a song, and
    /// never the whole pool once anything has played, so the just-played tail is left out.
    /// </summary>
    public static int WindowSize(IReadOnlyList<ShuffleCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        var firstPlayedIndex = IndexOfFirstPlayed(candidates);
        var anythingPlayed = firstPlayedIndex != -1;
        var neverPlayedCount = anythingPlayed ? firstPlayedIndex : candidates.Count;

        var fractional = (int)Math.Floor(candidates.Count * LeastRecentlyPlayedFraction);
        var window = Math.Max(Math.Max(fractional, neverPlayedCount), 1);

        if (!anythingPlayed)
        {
            return window;
        }

        // A single-song pool has no other song to play, so it replays.
        return Math.Max(1, Math.Min(window, candidates.Count - 1));
    }

    /// <summary>The next song, or null for an empty pool. <paramref name="random"/> behaves like Math.random: [0, 1).</summary>
    public static string? SelectNext(IReadOnlyList<ShuffleCandidate> candidates, Func<double> random)
    {
        var window = WindowSize(candidates);
        if (window == 0)
        {
            return null;
        }

        // Clamped rather than trusted, as in the app: a random of exactly 1 must not reach past the window.
        var index = Math.Min(window - 1, Math.Max(0, (int)Math.Floor(random() * window)));
        return candidates[index].SongId;
    }

    /// <summary>
    /// The pool as it will look once <paramref name="played"/> have played, in that order: moved to the back, newest
    /// last. Only songs in the pool move. The app's <c>asIfJustPlayed</c>.
    /// </summary>
    public static List<ShuffleCandidate> AsIfJustPlayed(IReadOnlyList<ShuffleCandidate> candidates,
        IReadOnlyList<string> played, DateTime now)
    {
        var playedSet = played.ToHashSet(StringComparer.Ordinal);
        var inPool = candidates.Select(c => c.SongId).ToHashSet(StringComparer.Ordinal);
        var stillAhead = candidates.Where(c => !playedSet.Contains(c.SongId));
        var movedBack = played
            .Distinct(StringComparer.Ordinal)
            .Where(inPool.Contains)
            .Select((songId, index) => new ShuffleCandidate(songId, now.AddMilliseconds(index)));

        return [.. stillAhead, .. movedBack];
    }

    private static int IndexOfFirstPlayed(IReadOnlyList<ShuffleCandidate> candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (HasBeenPlayed(candidates[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
