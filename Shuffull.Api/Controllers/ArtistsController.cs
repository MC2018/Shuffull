using MediatR;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Shuffull.Api.Commands.Artists.SetArtistImage;
using Shuffull.Api.Extensions;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Features.Artists.GetArtistsChanged;
using Shuffull.Core.Features.Artists.GetPendingArtistImages;
using Shuffull.Core.Features.Artists.SetArtistImage;

namespace Shuffull.Api.Controllers;

/// <summary>
/// Artist photos (shuffull-workspace#183). The producer polls <c>pending-images</c> for artists without a photo and
/// reports each one back through <c>PUT {artistId}/image</c>; the app pages <c>changed</c> to learn each artist's
/// photo, served at <c>/artistart/{imageHash}.jpg</c>. Thin controller: it dispatches through MediatR and maps the
/// <see cref="Nut.Results.Result"/>.
/// </summary>
[ApiController]
[Route("api/v1/artists")]
public class ArtistsController : ControllerBase
{
    /// <summary>The largest photo upload accepted. The producer should ask its sources for a thumbnail, not an original.</summary>
    public const long MaxImageBytes = 20_000_000;

    private readonly IMediator _mediator;

    public ArtistsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Any signed-in user: artists changed after (<paramref name="afterDate"/>, <paramref name="afterId"/>), 500 per
    /// page, each with its <c>imageHash</c>.
    /// </summary>
    [HttpGet("changed")]
    [Authorize]
    public async Task<IActionResult> GetArtistsChanged([FromQuery] DateTime afterDate, [FromQuery] string? afterId, CancellationToken cancellationToken)
        => this.ToActionResult(await _mediator.Send(new GetArtistsChangedQuery(afterDate, afterId), cancellationToken));

    /// <summary>
    /// Producer: artists that still need a photo, never-searched first. Each comes with some of its songs, for the
    /// wrong-person check. Handing one out leases it for an hour. Shared-secret guarded.
    /// </summary>
    [HttpGet("pending-images")]
    [ProducerKey]
    public async Task<IActionResult> GetPendingImages([FromQuery] int limit, CancellationToken cancellationToken)
        => this.ToActionResult(await _mediator.Send(new GetPendingArtistImagesQuery(limit), cancellationToken));

    /// <summary>
    /// Producer: the result of one artist's search, as multipart: a <c>details</c> JSON part
    /// (<see cref="SetArtistImageDetails"/>) and, when a photo was found, an <c>image</c> part. Without a photo,
    /// <c>details</c> says <c>noneFound: true</c> and the artist backs off (7 days, then 30). Shared-secret guarded.
    /// </summary>
    [HttpPut("{artistId}/image")]
    [ProducerKey]
    [RequestSizeLimit(MaxImageBytes + 1_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxImageBytes + 1_000_000)]
    public async Task<IActionResult> SetImage(
        string artistId,
        [FromForm] string details,
        IFormFile? image,
        CancellationToken cancellationToken)
    {
        SetArtistImageDetails parsed;
        try
        {
            parsed = JsonConvert.DeserializeObject<SetArtistImageDetails>(details)
                ?? throw new JsonException("details deserialized to null.");
        }
        catch (JsonException ex)
        {
            return BadRequest($"Invalid details payload: {ex.Message}");
        }

        if (image is { Length: > MaxImageBytes })
        {
            return BadRequest($"The image is larger than {MaxImageBytes} bytes.");
        }

        byte[]? imageBytes = null;
        if (image is { Length: > 0 })
        {
            using var memoryStream = new MemoryStream();
            await image.CopyToAsync(memoryStream, cancellationToken);
            imageBytes = memoryStream.ToArray();
        }

        return this.ToActionResult(await _mediator.Send(
            new SetArtistImageCommand(artistId, parsed.Source ?? string.Empty, parsed.NoneFound, imageBytes), cancellationToken));
    }
}
