namespace Shuffull.Core.Tools;

/// <summary>
/// An endless shuffled order over a list of song ids, fixed by a seed, so a client that holds no list can still ask
/// "what is item N?" and get the same answer every time (the Alexa skill's play queue, Shuffull#157). The ids are
/// sorted first, so the order doesn't depend on how the database returned them.
///
/// <para>The queue never ends: position N falls in pass <c>N / count</c>, and each pass is its own shuffle of the whole
/// list, so every song plays once per pass. With three or more songs, a pass never starts with the song the one before it ended on;
/// with two, the same song can play twice in a row at the seam.</para>
///
/// <para>The generator is SplitMix64, written out here rather than <see cref="Random"/>, whose seeded sequence .NET
/// doesn't promise to keep across versions: an upgrade must not reorder a queue someone is listening to.</para>
/// </summary>
public static class SeededShuffle
{
    /// <summary>The id at <paramref name="position"/> (0 or more) of the queue <paramref name="seed"/> picks.</summary>
    public static string ItemAt(IReadOnlyCollection<string> ids, long seed, long position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        if (ids.Count == 0)
        {
            throw new ArgumentException("There is nothing to shuffle.", nameof(ids));
        }

        var pass = position / ids.Count;
        var order = Pass(ids, seed, pass);
        return order[(int)(position % ids.Count)];
    }

    /// <summary>One full pass of the queue: every id once, in this pass's order.</summary>
    public static string[] Pass(IReadOnlyCollection<string> ids, long seed, long pass)
    {
        var order = RawPass(ids, seed, pass);

        // With three or more songs, swapping the first two leaves the last in place, so this never changes the song the
        // next pass compares against.
        if (pass > 0 && order.Length > 2 && order[0] == RawPass(ids, seed, pass - 1)[^1])
        {
            (order[0], order[1]) = (order[1], order[0]);
        }

        return order;
    }

    private static string[] RawPass(IReadOnlyCollection<string> ids, long seed, long pass)
    {
        var order = ids.Order(StringComparer.Ordinal).ToArray();
        var state = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL ^ (ulong)pass * 0xD1B54A32D192ED03UL);

        // Fisher-Yates from the end. The modulo bias of a 64-bit value over a list this size is far too small to hear.
        for (var i = order.Length - 1; i > 0; i--)
        {
            var j = (int)(Next(ref state) % (ulong)(i + 1));
            (order[i], order[j]) = (order[j], order[i]);
        }

        return order;
    }

    private static ulong Next(ref ulong state)
    {
        var z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
