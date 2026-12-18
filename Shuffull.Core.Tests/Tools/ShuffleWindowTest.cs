using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Tools;

/// <summary>
/// <see cref="ShuffleWindow"/> is a port of ShuffullApp's <c>app/tools/shuffle.ts</c>, so these are the app's own cases
/// (<c>tests/shuffle.test.ts</c>), with the same numbers. If one fails, the server and the app shuffle differently.
/// </summary>
public class ShuffleWindowTest
{
    private static readonly DateTime Played0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary><paramref name="unplayed"/> never-played songs, then <paramref name="played"/> played ones, oldest first.</summary>
    private static List<ShuffleCandidate> Pool(int unplayed, int played) =>
    [
        .. Enumerable.Range(0, unplayed).Select(i => new ShuffleCandidate($"new-{i}", null)),
        .. Enumerable.Range(0, played).Select(i => new ShuffleCandidate($"played-{i}", Played0.AddSeconds(i))),
    ];

    [Fact]
    public void IsEmpty_OnlyForAnEmptyPool()
    {
        Assert.Equal(0, ShuffleWindow.WindowSize([]));
        Assert.Null(ShuffleWindow.SelectNext([], () => 0));
        Assert.NotNull(ShuffleWindow.SelectNext(Pool(0, 1), () => 0));
        Assert.NotNull(ShuffleWindow.SelectNext(Pool(1, 0), () => 0));
    }

    [Fact]
    public void NeverSelects_TheMostRecentlyPlayedSong()
    {
        for (var unplayed = 0; unplayed < 6; unplayed++)
        {
            for (var played = 2; played < 40; played++)
            {
                var candidates = Pool(unplayed, played);
                var justPlayed = candidates[^1].SongId;
                for (var r = 0.0; r < 1; r += 0.01)
                {
                    Assert.NotEqual(justPlayed, ShuffleWindow.SelectNext(candidates, () => r));
                }
                Assert.NotEqual(justPlayed, ShuffleWindow.SelectNext(candidates, () => 0.999999));
            }
        }
    }

    [Fact]
    public void StaysInRange_ForARandomThatMisbehaves()
    {
        var candidates = Pool(2, 5);
        foreach (var r in new[] { -1.0, 1.0, 7.0 })
        {
            Assert.Contains(ShuffleWindow.SelectNext(candidates, () => r), candidates.Select(c => c.SongId));
        }
    }

    [Fact]
    public void PrefersNeverPlayedSongs_WhileAnyRemain()
    {
        var candidates = Pool(40, 60);
        for (var r = 0.0; r < 1; r += 0.01)
        {
            Assert.StartsWith("new-", ShuffleWindow.SelectNext(candidates, () => r));
        }
    }

    [Fact]
    public void FallsBack_ToTheLeastRecentlyPlayed30Percent()
    {
        var candidates = Pool(0, 100);

        Assert.Equal(30, ShuffleWindow.WindowSize(candidates));
        Assert.Equal("played-29", ShuffleWindow.SelectNext(candidates, () => 0.999999));
    }

    [Fact]
    public void ASingleSongPool_ReplaysIt()
    {
        Assert.Equal("played-0", ShuffleWindow.SelectNext(Pool(0, 1), () => 0));
        Assert.Equal("new-0", ShuffleWindow.SelectNext(Pool(1, 0), () => 0));
    }

    [Fact]
    public void ATinyPlayedPool_StillHasChoice_ButNotTheTail()
    {
        var candidates = Pool(0, 3);

        Assert.InRange(ShuffleWindow.WindowSize(candidates), 1, 2);
        Assert.NotEqual("played-2", ShuffleWindow.SelectNext(candidates, () => 0.99));
    }

    [Fact]
    public void UsesTheWholePool_OnlyWhileNothingHasPlayed()
    {
        Assert.Equal(10, ShuffleWindow.WindowSize(Pool(10, 0)));
        Assert.Equal(3, ShuffleWindow.WindowSize(Pool(3, 7)));
    }

    [Fact]
    public void CountsTheMinValueSeed_AndAMissingRow_AsNeverPlayed()
    {
        List<ShuffleCandidate> candidates =
        [
            new("missing", null),
            new("seeded", DateTime.MinValue),
            new("epoch", DateTime.UnixEpoch),
            new("played", Played0),
        ];

        Assert.Equal(3, ShuffleWindow.WindowSize(candidates));
    }

    [Fact]
    public void AsIfJustPlayed_MovesTheLinedUpSongsToTheBack_InPlayOrder()
    {
        var now = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

        var result = ShuffleWindow.AsIfJustPlayed(Pool(3, 2), ["new-1", "played-0"], now);

        Assert.Equal(["new-0", "new-2", "played-1", "new-1", "played-0"], result.Select(c => c.SongId));
        Assert.Equal([now, now.AddMilliseconds(1)], result.TakeLast(2).Select(c => c.LastPlayed!.Value));
        Assert.Equal(["new-0", "new-1"], ShuffleWindow.AsIfJustPlayed(Pool(2, 0), ["elsewhere"], now).Select(c => c.SongId));
    }

    [Fact]
    public void NeverPicks_TheSongsLinedUpAhead_WhenThePoolHasRoom()
    {
        string[] lined = ["new-0", "new-1"];
        var candidates = ShuffleWindow.AsIfJustPlayed(Pool(10, 40), lined, DateTime.UtcNow);

        for (var i = 0; i < 100; i++)
        {
            Assert.DoesNotContain(ShuffleWindow.SelectNext(candidates, () => i / 100.0), lined);
        }
    }
}
