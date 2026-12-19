using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nut.Results;
using Shuffull.Api.Services;
using Shuffull.Api.Services.FileStorage;
using Shuffull.Core.Errors;
using Shuffull.Core.Tools;
using SkiaSharp;

namespace Shuffull.Core.Tests.Services;

/// <summary>
/// Artist photos land under the artist art folder, named by the SHA-256 of the stored JPEG plus ".jpg". The folder
/// defaults to an "artists" folder inside album art so prod needs no new mount. A bad image is the producer's fault
/// (400); a disk fault is a 500 the producer retries.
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
        return new ArtistArtStore(configuration, storage ?? new LocalFileStorageService(), NullLogger<ArtistArtStore>.Instance);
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

    /// <summary>A storage double that runs on the real disk, so a test can break one step.</summary>
    private static Mock<IFileStorageService> RealStorage()
    {
        var real = new LocalFileStorageService();
        var storage = new Mock<IFileStorageService>();
        storage.Setup(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((string p, Stream st, bool o, CancellationToken c) => real.UploadFileAsync(p, st, o, c));
        storage.Setup(s => s.MoveFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((string from, string to, bool o, CancellationToken c) => real.MoveFileAsync(from, to, o, c));
        storage.Setup(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string p, CancellationToken c) => real.DeleteFileAsync(p, c));
        storage.Setup(s => s.GetFileSize(It.IsAny<string>())).Returns((string p) => real.GetFileSize(p));
        return storage;
    }

    [Fact]
    public async Task AConcurrentUploadOfTheSamePhoto_MovingInFirst_IsASuccess()
    {
        var storage = RealStorage();
        // The other upload's identical copy lands between this one's existence check and its move.
        storage.Setup(s => s.MoveFileAsync(It.IsAny<string>(), It.IsAny<string>(), false, It.IsAny<CancellationToken>()))
            .Returns(async (string from, string to, bool o, CancellationToken c) =>
            {
                File.Copy(from, to);
                return await new LocalFileStorageService().MoveFileAsync(from, to, o, c);
            });
        var store = Store(storage.Object);

        var result = await store.SaveAsync(Photo(SKColors.Red));

        var path = store.PathFor(result.Get());
        Assert.Equal(result.Get(), Hasher.ShaHash(await File.ReadAllBytesAsync(path)));
        // Its own temporary copy is cleaned up.
        Assert.Equal([path], Directory.GetFiles(Path.Combine(_root, "artists")));
    }

    [Fact]
    public async Task AFailedMove_IsAServerFault_AndLeavesNoTemporaryFile()
    {
        var storage = RealStorage();
        storage.Setup(s => s.MoveFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Error(new IOException("read-only")));

        var result = await Store(storage.Object).SaveAsync(Photo(SKColors.Red));

        Assert.Equal(ErrorKind.ServerFault, Assert.IsType<KindedError>(result.GetError()).Kind);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "artists")));
    }

    [Fact]
    public async Task AHalfWrittenUpload_IsAServerFault_AndLeavesNoTemporaryFile()
    {
        var storage = RealStorage();
        // The disk fills mid-write: part of the file is there, and the write reports an error.
        Directory.CreateDirectory(Path.Combine(_root, "artists"));
        storage.Setup(s => s.UploadFileAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(async (string p, Stream st, bool o, CancellationToken c) =>
            {
                await File.WriteAllBytesAsync(p, [1, 2, 3], c);
                return Result.Error(new IOException("disk full"));
            });

        var result = await Store(storage.Object).SaveAsync(Photo(SKColors.Red));

        Assert.Equal(ErrorKind.ServerFault, Assert.IsType<KindedError>(result.GetError()).Kind);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "artists")));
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
