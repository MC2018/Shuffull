using Microsoft.Extensions.Configuration;
using Moq;
using Nut.Results;
using Shuffull.Api.Services;
using Shuffull.Api.Services.FileStorage;
using Shuffull.Core.Errors;
using Shuffull.Core.Tools;
using SkiaSharp;

namespace Shuffull.Core.Tests.Services;

/// <summary>
/// Artist photos land as &lt;sha256-of-the-jpeg&gt;.jpg under the artist art folder, which defaults to an "artists"
/// folder inside album art so prod needs no new mount. A bad image is the producer's fault (400); a disk fault is a
/// 500 the producer retries.
/// </summary>
public sealed class ArtistArtStoreTest : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"artist-art-{Guid.NewGuid():N}");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ArtistArtStore Store(IFileStorageService? storage = null, string? artistArtDirectory = null)
    {
        Directory.CreateDirectory(_root);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Shuffull:Files:AlbumArtDirectory"] = _root,
                ["Shuffull:Files:ArtistArtDirectory"] = artistArtDirectory,
            })
            .Build();
        return new ArtistArtStore(configuration, storage ?? new LocalFileStorageService());
    }

    internal static byte[] Photo(SKColor color, int width = 600, int height = 400)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public async Task APhoto_IsWrittenAsItsHash_InsideAlbumArtByDefault()
    {
        var store = Store();

        var hash = (await store.SaveAsync(Photo(SKColors.Red))).Get();

        var path = Path.Combine(_root, "artists", $"{hash}.jpg");
        Assert.Equal(path, store.PathFor(hash));
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(hash, Hasher.ShaHash(bytes));
        using var stored = SKBitmap.Decode(bytes);
        Assert.Equal(512, stored.Width);
        Assert.Equal(512, stored.Height);
        // No temporary file is left behind.
        Assert.Equal([path], Directory.GetFiles(Path.Combine(_root, "artists")));
    }

    [Fact]
    public async Task AConfiguredFolder_IsUsed()
    {
        var folder = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(folder);

        var hash = (await Store(artistArtDirectory: folder).SaveAsync(Photo(SKColors.Red))).Get();

        Assert.True(File.Exists(Path.Combine(folder, $"{hash}.jpg")));
    }

    [Fact]
    public async Task TheSamePhotoTwice_IsOneFile()
    {
        var store = Store();

        var first = (await store.SaveAsync(Photo(SKColors.Red))).Get();
        var second = (await store.SaveAsync(Photo(SKColors.Red))).Get();
        var other = (await store.SaveAsync(Photo(SKColors.Blue))).Get();

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_root, "artists")).Length);
    }

    [Fact]
    public async Task AnUndecodableImage_IsInvalid()
    {
        var result = await Store().SaveAsync("not an image"u8.ToArray());

        Assert.Equal(ErrorKind.Invalid, Assert.IsType<KindedError>(result.GetError()).Kind);
    }

    [Fact]
    public async Task AWriteFailure_IsAServerFault()
    {
        var storage = new Mock<IFileStorageService>();
        storage.Setup(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Error(new IOException("disk full")));

        var result = await Store(storage.Object).SaveAsync(Photo(SKColors.Red));

        Assert.Equal(ErrorKind.ServerFault, Assert.IsType<KindedError>(result.GetError()).Kind);
    }
}
