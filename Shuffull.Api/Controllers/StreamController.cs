using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Shuffull.Api.Configuration;
using Shuffull.Api.Services;
using Shuffull.Core.Persistence;

namespace Shuffull.Api.Controllers;

/// <summary>
/// Serves one song's audio to a holder of a signed link from <see cref="StreamLinks"/> (Shuffull#157). No sign-in:
/// speakers fetch by URL alone, so the signature is the whole check. Range requests work, so a speaker can seek and
/// resume.
/// </summary>
[ApiController]
[Route("api/v1/stream")]
public class StreamController(ShuffullContext context, StreamLinks streamLinks, IConfiguration configuration) : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>A missing, wrong or expired signature is a 403; a song that's gone is a 404.</summary>
    [HttpGet("{songId}")]
    public async Task<IActionResult> Get(string songId, [FromQuery] long exp, [FromQuery] string? sig,
        CancellationToken cancellationToken)
    {
        // The link is the credential, so no cache along the way (Cloudflare included) may keep the audio under it.
        Response.Headers.CacheControl = "private, no-store";

        if (!streamLinks.IsValid(songId, exp, sig))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var song = await context.Songs
            .AsNoTracking()
            .Where(s => s.SongId == songId)
            .Select(s => new { s.FileHash, s.FileExtension })
            .FirstOrDefaultAsync(cancellationToken);
        if (song is null || string.IsNullOrEmpty(song.FileHash))
        {
            return NotFound();
        }

        var files = configuration.GetSection(ShuffullFilesConfiguration.FilesConfigurationSection).Get<ShuffullFilesConfiguration>()
            ?? throw new InvalidOperationException("Files configuration is not set.");
        var path = Path.GetFullPath(Path.Combine(files.MusicRootDirectory, $"{song.FileHash}{song.FileExtension}"));
        if (!System.IO.File.Exists(path))
        {
            return NotFound();
        }

        if (!ContentTypes.TryGetContentType(path, out var contentType))
        {
            contentType = "application/octet-stream";
        }
        return PhysicalFile(path, contentType, enableRangeProcessing: true);
    }
}
