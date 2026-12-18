using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Nut.Results;
using Shuffull.Api.Extensions;
using Shuffull.Api.Services;
using Shuffull.Core.Features.Songs.GetSongMediaFile;

namespace Shuffull.Api.Controllers;

/// <summary>
/// Serves one song's audio to a holder of a signed link from <see cref="StreamLinks"/> (Shuffull#157). No sign-in:
/// speakers fetch by URL alone, so the signature is the whole check. Range requests work, so a speaker can seek and
/// resume.
/// </summary>
[ApiController]
[Route("api/v1/stream")]
public class StreamController(IMediator mediator, StreamLinks streamLinks, SongMediaStore mediaStore) : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>A missing, wrong or expired signature is a 403; a song or file that's gone is a 404.</summary>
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

        var file = await mediator.Send(new GetSongMediaFileQuery(songId), cancellationToken);
        if (file.IsError)
        {
            return this.ToActionResult(file);
        }

        var (fileHash, fileExtension) = file.Get();
        var path = Path.GetFullPath(mediaStore.AudioPath(fileHash, fileExtension));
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
