using MediatR;
using Microsoft.AspNetCore.Mvc;
using Shuffull.Api.Extensions;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Features.PlayQueue.GetPlayQueueItem;
using Shuffull.Core.Models.Database;

namespace Shuffull.Api.Controllers;

/// <summary>
/// A stateless shuffled queue for players that can't sync the library, today the Alexa skill (Shuffull#157). The
/// caller keeps (playlist, seed, position) and asks for one item at a time.
/// </summary>
[ApiController]
[Route("api/v1/play-queue")]
public class PlayQueueController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// The song at <paramref name="position"/> of the shuffle <paramref name="seed"/> makes of the caller's library
    /// (no <paramref name="playlistId"/>) or of one of their playlists, with a signed stream link. A playlist that is
    /// missing, someone else's or empty is a 404.
    /// </summary>
    [HttpGet("item")]
    [Authorize]
    public async Task<IActionResult> GetItem([FromCurrentUser] User user, [FromQuery] string? playlistId,
        [FromQuery] long seed, [FromQuery] long position, CancellationToken cancellationToken)
        => this.ToActionResult(await mediator.Send(
            new GetPlayQueueItemQuery(user.UserId, playlistId, seed, position), cancellationToken));
}
