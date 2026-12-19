using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Errors;
using Shuffull.Core.Features.Artists.SetArtistImage;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Services;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Features.Artists;

public class SetArtistImageHandlerTest : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Photo = [1, 2, 3];

    private readonly DatabaseFixture _database = new();
    private readonly FakeArtStore _store = new();

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class FakeArtStore : IArtistArtStore
    {
        public Result<string> Next { get; set; } = Result.Ok("new-hash");
        public List<byte[]> Saved { get; } = [];

        public Task<Result<string>> SaveAsync(byte[] imageBytes, CancellationToken cancellationToken = default)
        {
            Saved.Add(imageBytes);
            return Task.FromResult(Next);
        }
    }

    private async Task<Result<SetArtistImageResponse>> HandleAsync(SetArtistImageCommand command, DateTime? now = null)
    {
        var handler = new SetArtistImageHandler(_database.CreateContext(), _store, new ManualTimeProvider(now ?? Now));
        return await handler.Handle(command, CancellationToken.None);
    }

    private async Task<Artist> ReloadAsync(string id = "a") =>
        await _database.CreateContext().Artists.AsNoTracking().SingleAsync(a => a.ArtistId == id);

    private async Task SeedAsync(string? imageHash = null, int attempts = 0, DateTime? nextAttempt = null, int handOuts = 0)
    {
        _database.Context.AddArtist("a", imageHash, attempts, nextAttempt, handOuts: handOuts);
        await _database.Context.SaveChangesAsync();
    }

    [Fact]
    public async Task APhoto_IsStored_ResetsTheBackoff_AndBumpsVersion()
    {
        await SeedAsync(attempts: 2, nextAttempt: Now.AddHours(1), handOuts: 3);

        var result = await HandleAsync(new SetArtistImageCommand("a", " deezer ", false, Photo));

        Assert.Equal(new SetArtistImageResponse("a", SetArtistImageResponse.Stored, "new-hash", null), result.Get());
        Assert.Same(Photo, Assert.Single(_store.Saved));
        var artist = await ReloadAsync();
        Assert.Equal("new-hash", artist.ImageHash);
        Assert.Equal("deezer", artist.ImageSource);
        Assert.Equal(0, artist.ImageAttempts);
        Assert.Equal(0, artist.ImageHandOuts);
        Assert.Null(artist.NextImageAttemptAt);
        Assert.Equal(Now, artist.Version);
    }

    [Fact]
    public async Task APhoto_ReplacesAnExistingOne()
    {
        await SeedAsync(imageHash: "old-hash");

        var result = await HandleAsync(new SetArtistImageCommand("a", "wikipedia", false, Photo));

        Assert.Equal(SetArtistImageResponse.Stored, result.Get().Outcome);
        Assert.Equal("new-hash", (await ReloadAsync()).ImageHash);
    }

    [Fact]
    public async Task NoneFound_BacksOffSevenDays_ThenThirty_WithoutAVersionBump()
    {
        await SeedAsync(handOuts: 3);

        var first = await HandleAsync(new SetArtistImageCommand("a", "deezer,wikipedia", true, null));

        Assert.Equal(new SetArtistImageResponse("a", SetArtistImageResponse.NoneFound, null, Now.AddDays(7)), first.Get());
        var artist = await ReloadAsync();
        Assert.Equal(1, artist.ImageAttempts);
        // A report resets the hand-out lease ladder.
        Assert.Equal(0, artist.ImageHandOuts);
        Assert.Equal(Now.AddDays(7), artist.NextImageAttemptAt);
        Assert.Equal("deezer,wikipedia", artist.ImageSource);
        Assert.Null(artist.ImageHash);
        Assert.Equal(ArtistTestData.OldVersion, artist.Version);

        var later = Now.AddDays(7);
        Assert.Equal(later.AddDays(30), (await HandleAsync(new SetArtistImageCommand("a", "deezer", true, null), later)).Get().NextAttemptAt);
        var third = later.AddDays(30);
        Assert.Equal(third.AddDays(30), (await HandleAsync(new SetArtistImageCommand("a", "deezer", true, null), third)).Get().NextAttemptAt);
        Assert.Equal(3, (await ReloadAsync()).ImageAttempts);
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public async Task NoneFound_ForAnArtistWithAPhoto_KeepsIt()
    {
        await SeedAsync(imageHash: "old-hash");

        var result = await HandleAsync(new SetArtistImageCommand("a", "deezer", true, null));

        Assert.Equal(new SetArtistImageResponse("a", SetArtistImageResponse.Kept, "old-hash", null), result.Get());
        var artist = await ReloadAsync();
        Assert.Equal("old-hash", artist.ImageHash);
        Assert.Equal(0, artist.ImageAttempts);
        Assert.Null(artist.NextImageAttemptAt);
    }

    [Fact]
    public async Task NoImageAndNoNoneFound_IsInvalid_WithoutThePipeline()
    {
        await SeedAsync();

        var result = await HandleAsync(new SetArtistImageCommand("a", "deezer", false, null));

        Assert.Equal(ErrorKind.Invalid, Assert.IsType<KindedError>(result.GetError()).Kind);
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public async Task AnUnknownArtist_IsNotFound()
    {
        var result = await HandleAsync(new SetArtistImageCommand("nobody", "deezer", false, Photo));

        Assert.Equal(ErrorKind.NotFound, Assert.IsType<KindedError>(result.GetError()).Kind);
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public async Task AStoreError_IsPassedOn_AndChangesNothing()
    {
        await SeedAsync(attempts: 1, nextAttempt: Now.AddHours(1));
        _store.Next = Result.Error<string>(new KindedError(ErrorKind.Invalid, "The artist photo could not be decoded."));

        var result = await HandleAsync(new SetArtistImageCommand("a", "deezer", false, Photo));

        Assert.Equal(ErrorKind.Invalid, Assert.IsType<KindedError>(result.GetError()).Kind);
        var artist = await ReloadAsync();
        Assert.Null(artist.ImageHash);
        Assert.Equal(1, artist.ImageAttempts);
        Assert.Equal(ArtistTestData.OldVersion, artist.Version);
    }

    [Theory]
    [InlineData(1, 7)]
    [InlineData(2, 30)]
    [InlineData(10, 30)]
    public void Backoff_IsSevenDaysAfterTheFirst_ThenThirty(int attempts, int days)
        => Assert.Equal(TimeSpan.FromDays(days), SetArtistImageHandler.Backoff(attempts));
}

public class SetArtistImageValidatorTest
{
    private readonly SetArtistImageValidator _validator = new();

    [Fact]
    public void AnImage_Passes() =>
        Assert.True(_validator.Validate(new SetArtistImageCommand("a", "deezer", false, [1])).IsValid);

    [Fact]
    public void NoneFound_Passes() =>
        Assert.True(_validator.Validate(new SetArtistImageCommand("a", "deezer", true, null)).IsValid);

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void BothOrNeither_Fails(bool noneFound, bool withImage) =>
        Assert.False(_validator.Validate(new SetArtistImageCommand("a", "deezer", noneFound, withImage ? [1] : null)).IsValid);

    [Fact]
    public void AnEmptyImage_CountsAsNoImage() =>
        Assert.False(_validator.Validate(new SetArtistImageCommand("a", "deezer", false, [])).IsValid);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankSource_Fails(string source) =>
        Assert.False(_validator.Validate(new SetArtistImageCommand("a", source, true, null)).IsValid);

    [Fact]
    public void AnOverLongSource_Fails() =>
        Assert.False(_validator.Validate(new SetArtistImageCommand("a", new string('x', Artist.MaxImageSourceLength + 1), true, null)).IsValid);
}
