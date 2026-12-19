using Nut.Results;
using Microsoft.EntityFrameworkCore;
using Shuffull.Core.Features.Artists.GetPendingArtistImages;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Features.Artists;

public class GetPendingArtistImagesHandlerTest : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseFixture _database = new();

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private Task<PendingArtistImagesResponse> HandleAsync(int limit = 0) =>
        HandleAtAsync(Now, limit);

    private async Task<PendingArtistImagesResponse> HandleAtAsync(DateTime now, int limit = 0)
    {
        var handler = new GetPendingArtistImagesHandler(_database.CreateContext(), new ManualTimeProvider(now));
        var result = await handler.Handle(new GetPendingArtistImagesQuery(limit), CancellationToken.None);
        Assert.True(result.IsOk);
        return result.Get();
    }

    private async Task<DateTime?> NextAttemptAsync(string artistId) =>
        (await _database.CreateContext().Artists.AsNoTracking().SingleAsync(a => a.ArtistId == artistId)).NextImageAttemptAt;

    [Fact]
    public async Task OnlyArtistsWithAKeptSong_NoPhoto_AndDue_AreHandedOut()
    {
        var context = _database.Context;
        context.AddArtist("due");
        context.AddArtist("has-photo", imageHash: "abc");
        context.AddArtist("backing-off", attempts: 1, nextAttempt: Now.AddDays(3));
        context.AddArtist("audition-only");
        context.AddArtist("no-songs");
        context.AddArtist("due-again", attempts: 1, nextAttempt: Now);
        context.AddSong("s1", artistIds: ["due", "has-photo", "backing-off", "due-again"]);
        context.AddSong("s2", exploratory: true, artistIds: ["audition-only"]);
        await context.SaveChangesAsync();

        var response = await HandleAsync();

        Assert.Equal(["due", "due-again"], response.Artists.Select(a => a.ArtistId));
        // The backlog counts the one backing off, not the photo, audition-only or songless ones.
        Assert.Equal(3, response.Remaining);
    }

    [Fact]
    public async Task NeverSearchedFirst_ThenMostKeptSongs_ThenId()
    {
        var context = _database.Context;
        context.AddArtist("b-one-song");
        context.AddArtist("a-one-song");
        context.AddArtist("c-two-songs");
        context.AddArtist("d-searched", attempts: 2, nextAttempt: Now.AddDays(-1));
        context.AddSong("s1", artistIds: ["b-one-song", "c-two-songs", "d-searched"]);
        context.AddSong("s2", artistIds: ["a-one-song", "c-two-songs", "d-searched"]);
        // An audition doesn't count toward the order.
        context.AddSong("s3", exploratory: true, artistIds: ["b-one-song"]);
        context.AddSong("s4", exploratory: true, artistIds: ["b-one-song"]);
        await context.SaveChangesAsync();

        var response = await HandleAsync();

        Assert.Equal(["c-two-songs", "a-one-song", "b-one-song", "d-searched"], response.Artists.Select(a => a.ArtistId));
    }

    [Fact]
    public async Task EachArtist_ComesWithItsSongs_KeptFirst()
    {
        var context = _database.Context;
        context.AddArtist("a");
        context.AddSong("s-b", externalId: "video-b", artistIds: ["a"]);
        context.AddSong("s-a", exploratory: true, artistIds: ["a"]);
        context.AddSong("s-c", artistIds: ["a"]);
        await context.SaveChangesAsync();

        var artist = Assert.Single((await HandleAsync()).Artists);

        Assert.Equal("Artist a", artist.Name);
        Assert.Equal(
            [new PendingArtistImageSong("s-b", "Song s-b", "video-b"), new PendingArtistImageSong("s-c", "Song s-c", null),
             new PendingArtistImageSong("s-a", "Song s-a", null)],
            artist.Songs);
    }

    [Fact]
    public async Task Songs_AreCappedPerArtist()
    {
        var context = _database.Context;
        context.AddArtist("a");
        for (var i = 0; i < GetPendingArtistImagesHandler.MaxSongsPerArtist + 5; i++)
        {
            context.AddSong($"s{i:D3}", artistIds: ["a"]);
        }
        await context.SaveChangesAsync();

        var artist = Assert.Single((await HandleAsync()).Artists);

        Assert.Equal(GetPendingArtistImagesHandler.MaxSongsPerArtist, artist.Songs.Count);
    }

    [Fact]
    public async Task HandingOut_LeasesTheArtistForAnHour()
    {
        var context = _database.Context;
        context.AddArtist("a");
        context.AddSong("s1", artistIds: ["a"]);
        await context.SaveChangesAsync();

        Assert.Single((await HandleAsync()).Artists);
        Assert.Equal(Now + GetPendingArtistImagesHandler.FirstLease, await NextAttemptAsync("a"));

        // Within the hour it sits out, but still counts as remaining.
        var during = await HandleAtAsync(Now.AddMinutes(30));
        Assert.Empty(during.Artists);
        Assert.Equal(1, during.Remaining);

        // Unreported after the hour, it comes back.
        Assert.Single((await HandleAtAsync(Now.AddHours(1))).Artists);
    }

    [Fact]
    public async Task EachUnreportedHandOut_DoublesTheLease_UpToADay()
    {
        var context = _database.Context;
        context.AddArtist("a");
        context.AddSong("s1", artistIds: ["a"]);
        await context.SaveChangesAsync();

        var at = Now;
        var leases = new List<TimeSpan>();
        for (var i = 0; i < 7; i++)
        {
            Assert.Single((await HandleAtAsync(at)).Artists);
            var next = (await NextAttemptAsync("a"))!.Value;
            leases.Add(next - at);
            at = next;
        }

        Assert.Equal(
            [1, 2, 4, 8, 16, 24, 24],
            leases.Select(l => l.TotalHours));
    }

    [Fact]
    public async Task AnArtistHandedOutWithoutAReport_SinksBelowFreshOnes()
    {
        var context = _database.Context;
        // More kept songs would put it first, but it has failed twice.
        context.AddArtist("failing", handOuts: 2);
        context.AddArtist("fresh");
        context.AddSong("s1", artistIds: ["failing", "fresh"]);
        context.AddSong("s2", artistIds: ["failing"]);
        await context.SaveChangesAsync();

        Assert.Equal(["fresh", "failing"], (await HandleAsync()).Artists.Select(a => a.ArtistId));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(5, 16)]
    [InlineData(6, 24)]
    [InlineData(40, 24)]
    public void LeaseFor_Doubles_AndCaps(int handOuts, int hours)
    {
        Assert.Equal(TimeSpan.FromHours(hours), GetPendingArtistImagesHandler.LeaseFor(handOuts));
    }

    [Fact]
    public async Task Limit_IsRespected_AndCapped()
    {
        var context = _database.Context;
        for (var i = 0; i < GetPendingArtistImagesHandler.MaxLimit + 5; i++)
        {
            context.AddArtist($"a{i:D3}");
        }
        context.AddSong("s1", artistIds: [.. Enumerable.Range(0, GetPendingArtistImagesHandler.MaxLimit + 5).Select(i => $"a{i:D3}")]);
        await context.SaveChangesAsync();

        Assert.Equal(2, (await HandleAsync(limit: 2)).Artists.Count);
        var capped = await HandleAsync(limit: 1000);
        Assert.Equal(GetPendingArtistImagesHandler.MaxLimit, capped.Artists.Count);
        // The first two calls leased 102; the rest are what a third call gets.
        Assert.Equal(["a102", "a103", "a104"], (await HandleAsync(limit: 1000)).Artists.Select(a => a.ArtistId));
        Assert.Equal(GetPendingArtistImagesHandler.MaxLimit + 5, capped.Remaining);
    }

    [Fact]
    public async Task ADefaultLimit_AppliesWhenNoneIsGiven()
    {
        var context = _database.Context;
        for (var i = 0; i < 30; i++)
        {
            context.AddArtist($"a{i:D3}");
        }
        context.AddSong("s1", artistIds: [.. Enumerable.Range(0, 30).Select(i => $"a{i:D3}")]);
        await context.SaveChangesAsync();

        Assert.Equal(25, (await HandleAsync()).Artists.Count);
    }
}
