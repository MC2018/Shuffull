using Nut.Results;
using Shuffull.Api.Configuration;
using Shuffull.Api.Services.FileStorage;
using Shuffull.Api.Tools;
using Shuffull.Core.Errors;
using Shuffull.Core.Services;
using Shuffull.Core.Tools;

namespace Shuffull.Api.Services;

/// <summary>
/// Host-side <see cref="IArtistArtStore"/>: crops the photo square and re-encodes it at album art's size and quality
/// (<see cref="ImageManipulator.ToArtistArtJpeg"/>), then writes it into
/// <see cref="ShuffullFilesConfiguration.ResolvedArtistArtDirectory"/>, named by its hash plus ".jpg", where
/// <c>/artistart</c> serves it.
/// The hash is the SHA-256 of the JPEG written, so the same photo uploaded twice is one file, and a file once written
/// never changes. It is written under a temporary name and then moved into place, so a crash mid-write never leaves a
/// half file under a served name.
/// </summary>
public class ArtistArtStore : IArtistArtStore
{
    /// <summary>The side of the stored square, as for album art.</summary>
    public const int Resolution = 512;

    private readonly IFileStorageService _fileStorageService;
    private readonly ILogger<ArtistArtStore> _logger;
    private readonly string _directory;

    public ArtistArtStore(IConfiguration configuration, IFileStorageService fileStorageService, ILogger<ArtistArtStore> logger)
    {
        var fileConfig = configuration.GetSection(ShuffullFilesConfiguration.FilesConfigurationSection).Get<ShuffullFilesConfiguration>()
            ?? throw new ArgumentNullException(nameof(configuration), "Files configuration section is missing.");
        _directory = fileConfig.ResolvedArtistArtDirectory;
        _fileStorageService = fileStorageService ?? throw new ArgumentNullException(nameof(fileStorageService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<string>> SaveAsync(byte[] imageBytes, CancellationToken cancellationToken = default)
    {
        // A bad upload is the producer's fault and fails the same way every time: a 400, not a retry.
        var jpeg = ImageManipulator.ToArtistArtJpeg(imageBytes, Resolution);
        if (jpeg.IsError)
        {
            return Result.Error<string>(new KindedError(ErrorKind.Invalid, jpeg.GetError().Message));
        }

        var bytes = jpeg.Get();
        var hash = Hasher.ShaHash(bytes);
        var path = PathFor(hash);
        if (Exists(path))
        {
            return Result.Ok(hash);
        }

        // A disk fault clears up by itself (or needs an operator), so the producer should retry: a 500.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        using (var stream = new MemoryStream(bytes))
        {
            var written = await _fileStorageService.UploadFileAsync(temporary, stream, overwrite: true, cancellationToken);
            if (written.IsError)
            {
                await DeleteTemporaryAsync(temporary, cancellationToken);
                return Result.Error<string>(StorageFault(written.GetError()));
            }
        }

        var moved = await _fileStorageService.MoveFileAsync(temporary, path, overwrite: false, cancellationToken);
        if (moved.IsError)
        {
            await DeleteTemporaryAsync(temporary, cancellationToken);
            // A concurrent upload of the same photo moved its identical copy in first: that is a success, and the
            // served file is never deleted and rewritten under a reader.
            if (!Exists(path))
            {
                return Result.Error<string>(StorageFault(moved.GetError()));
            }
        }

        return Result.Ok(hash);
    }

    /// <summary>Where the photo with <paramref name="hash"/> lives.</summary>
    public string PathFor(string hash) => Path.Combine(_directory, $"{hash}.jpg");

    private bool Exists(string path) => _fileStorageService.GetFileSize(path) is not null;

    /// <summary>
    /// Best-effort: a leftover temporary file is never served (only hash-named files are linked), so failing to remove
    /// it doesn't fail the upload. It is logged, so a folder filling with them gets noticed.
    /// </summary>
    private async Task DeleteTemporaryAsync(string temporary, CancellationToken cancellationToken)
    {
        if (_fileStorageService.GetFileSize(temporary) is null)
        {
            return;
        }

        var deleted = await _fileStorageService.DeleteFileAsync(temporary, cancellationToken);
        if (deleted.IsError)
        {
            _logger.LogWarning("Failed to delete temporary artist photo '{Path}': {Error}", temporary, deleted.GetError().Message);
        }
    }

    private static KindedError StorageFault(Exception error)
        => new(ErrorKind.ServerFault, $"The artist photo could not be stored: {error.Message}", error);
}
