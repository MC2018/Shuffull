using Shuffull.Core.Tools;

namespace Shuffull.Core.Tests.Tools;

/// <summary>
/// The Alexa skill keeps only (seed, position), so the same pair must give the same song on every call, each pass must
/// play every song once, and a new pass must not open with the song that just ended.
/// </summary>
public class SeededShuffleTest
{
    private static readonly string[] Songs = Enumerable.Range(0, 25).Select(i => $"song-{i:D2}").ToArray();

    [Fact]
    public void SameSeedAndPosition_AlwaysGiveTheSameSong()
    {
        var first = Enumerable.Range(0, 60).Select(p => SeededShuffle.ItemAt(Songs, 42, p)).ToList();
        var again = Enumerable.Range(0, 60).Select(p => SeededShuffle.ItemAt(Songs, 42, p)).ToList();

        Assert.Equal(first, again);
    }

    [Fact]
    public void TheInputOrder_DoesNotMatter()
    {
        var reversed = Songs.Reverse().ToArray();

        Assert.Equal(SeededShuffle.Pass(Songs, 7, 0), SeededShuffle.Pass(reversed, 7, 0));
    }

    [Fact]
    public void DifferentSeeds_GiveDifferentOrders()
    {
        Assert.NotEqual(SeededShuffle.Pass(Songs, 1, 0), SeededShuffle.Pass(Songs, 2, 0));
        Assert.NotEqual(Songs.Order(StringComparer.Ordinal), SeededShuffle.Pass(Songs, 1, 0));
    }

    [Fact]
    public void EachPass_PlaysEverySongOnce_InANewOrder()
    {
        for (var pass = 0; pass < 5; pass++)
        {
            var order = Enumerable.Range(0, Songs.Length)
                .Select(i => SeededShuffle.ItemAt(Songs, 99, pass * Songs.Length + i))
                .ToList();
            Assert.Equal(Songs.Order(StringComparer.Ordinal), order.Order(StringComparer.Ordinal));
        }
        Assert.NotEqual(SeededShuffle.Pass(Songs, 99, 0), SeededShuffle.Pass(Songs, 99, 1));
    }

    [Fact]
    public void ANewPass_NeverOpensWithTheSongThatJustEnded()
    {
        var songs = new[] { "a", "b", "c" };
        for (long seed = 0; seed < 200; seed++)
        {
            for (long pass = 1; pass < 6; pass++)
            {
                Assert.NotEqual(SeededShuffle.Pass(songs, seed, pass - 1)[^1], SeededShuffle.Pass(songs, seed, pass)[0]);
            }
        }
    }

    [Fact]
    public void OneSong_PlaysForever()
    {
        Assert.Equal("only", SeededShuffle.ItemAt(["only"], 5, 0));
        Assert.Equal("only", SeededShuffle.ItemAt(["only"], 5, 1_000_000));
    }

    [Fact]
    public void NoSongsOrANegativePosition_Throw()
    {
        Assert.Throws<ArgumentException>(() => SeededShuffle.ItemAt([], 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SeededShuffle.ItemAt(Songs, 1, -1));
    }
}
