using Nut.Results;
using Shuffull.Core.Features.Artists.GetArtistsChanged;
using Shuffull.Core.Models.Dtos;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Features.Artists;

public class GetArtistsChangedHandlerTest : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseFixture _database = new();

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<GetArtistsChangedResponse> HandleAsync(DateTime afterDate, string? afterId = null)
    {
        var result = await new GetArtistsChangedHandler(_database.CreateContext())
            .Handle(new GetArtistsChangedQuery(afterDate, afterId), CancellationToken.None);
        Assert.True(result.IsOk);
        return result.Get();
    }

    [Fact]
    public async Task ReturnsArtistsAfterTheCursor_InVersionOrder_WithTheirPhoto()
    {
        var context = _database.Context;
        context.AddArtist("before", version: T0.AddSeconds(-1));
        context.AddArtist("at", version: T0);
        context.AddArtist("later", imageHash: "abc", version: T0.AddSeconds(2));
        context.AddArtist("soon", version: T0.AddSeconds(1));
        await context.SaveChangesAsync();

        var response = await HandleAsync(T0);

        Assert.Equal(
            [new ArtistDto("soon", "Artist soon", null, T0.AddSeconds(1)), new ArtistDto("later", "Artist later", "abc", T0.AddSeconds(2))],
            response.Artists);
        Assert.True(response.EndOfList);
    }

    [Fact]
    public async Task ATieLargerThanAPage_IsSteppedThroughWithAfterId()
    {
        var context = _database.Context;
        var count = GetArtistsChangedHandler.PageSize + 3;
        for (var i = 0; i < count; i++)
        {
            context.AddArtist($"a{i:D4}", version: T0);
        }
        await context.SaveChangesAsync();

        var first = await HandleAsync(DateTime.MinValue);
        Assert.Equal(GetArtistsChangedHandler.PageSize, first.Artists.Count);
        Assert.False(first.EndOfList);

        var last = first.Artists[^1];
        var second = await HandleAsync(last.Version, last.ArtistId);

        Assert.Equal(["a0500", "a0501", "a0502"], second.Artists.Select(a => a.ArtistId));
        Assert.True(second.EndOfList);
    }

    [Fact]
    public async Task AnUnspecifiedKindCursor_IsReadAsUtc()
    {
        _database.Context.AddArtist("a", version: T0.AddSeconds(1));
        await _database.Context.SaveChangesAsync();

        var response = await HandleAsync(DateTime.SpecifyKind(T0, DateTimeKind.Unspecified));

        Assert.Single(response.Artists);
    }
}

public class GetArtistsChangedValidatorTest
{
    private readonly GetArtistsChangedValidator _validator = new();

    [Fact]
    public void FirstSync_Passes()
        => Assert.True(_validator.Validate(new GetArtistsChangedQuery(DateTime.MinValue)).IsValid);

    [Fact]
    public void OverLongAfterId_Fails()
        => Assert.False(_validator.Validate(
            new GetArtistsChangedQuery(DateTime.UtcNow, new string('a', GetArtistsChangedValidator.MaxIdLength + 1))).IsValid);
}
