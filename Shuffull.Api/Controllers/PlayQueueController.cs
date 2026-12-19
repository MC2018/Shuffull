using MediatR;
using Microsoft.AspNetCore.Mvc;
using Shuffull.Api.Commands.PlayQueue.PickNextSong;
using Shuffull.Api.Extensions;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Features.PlayQueue.DescribePlayQueueSource;
using Shuffull.Core.Features.PlayQueue.GetPlayQueueCatalog;
using Shuffull.Core.Features.PlayQueue.GetPlayQueueSong;
using Shuffull.Core.Features.PlayQueue.GetPreviousSong;
using Shuffull.Core.Features.PlayQueue.PickNextSong;
using Shuffull.Core.Models.Database;

namespace Shuffull.Api.Controllers;

/// <summary>
/// A shuffled queue for players that can't sync the library, today the Alexa skill (Shuffull#157). The server picks
/// each song by the app's own shuffle rules, so the caller keeps only the source and the song playing now. A source is
/// <c>library</c>, <c>playlist:{id}</c>, <c>jam:{id}</c> (a Genre Jam) or <c>song:{id}</c>.
///
/// <para>Everything lives under <c>/api/v1/play-queue</c> because that is all a play-scoped token may call
/// (<c>JwtMiddleware</c>).</para>
/// </summary>
[ApiController]
[Route("api/v1/play-queue")]
public class PlayQueueController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// The source's name, if it has songs to play: a check before playback starts that counts no play. A source that
    /// is missing, someone else's or empty is a 404.
    /// </summary>
    [HttpGet("source")]
    [Authorize]
    public async Task<IActionResult> Source([FromCurrentUser] User user, [FromQuery] string? source,
        CancellationToken cancellationToken)
        => this.ToActionResult(await mediator.Send(new DescribePlayQueueSourceQuery(user.UserId, source ?? ""), cancellationToken));

    /// <summary>
    /// The names the skill's catalogs hold: the caller's playlists and Genre Jams, and every song the library shuffle
    /// can play (Shuffull#162). The catalog sync job reads this with its play-scoped token. Counts no play.
    /// </summary>
    [HttpGet("catalog")]
    [Authorize]
    public async Task<IActionResult> Catalog([FromCurrentUser] User user, CancellationToken cancellationToken)
        => this.ToActionResult(await mediator.Send(new GetPlayQueueCatalogQuery(user.UserId), cancellationToken));

    /// <summary>
    /// Picks the next song after <see cref="NextSongRequest.AfterSongId"/> (none: the first) and counts it as played,
    /// with a signed stream link. A source that is missing, someone else's or empty is a 404.
    /// </summary>
    [HttpPost("next")]
    [Authorize]
    public async Task<IActionResult> Next([FromCurrentUser] User user, [FromBody] NextSongRequest request,
        CancellationToken cancellationToken)
        => this.ToActionResult(await mediator.Send(
            new PickNextSongCommand(user.UserId, request.Source ?? "", request.AfterSongId), cancellationToken));

    /// <summary>The song played before <paramref name="songId"/> in this source; a 404 if there is none.</summary>
    [HttpGet("previous")]
    [Authorize]
    public async Task<IActionResult> Previous([FromCurrentUser] User user, [FromQuery] string? source,
        [FromQuery] string? songId, CancellationToken cancellationToken)
        => this.ToActionResult(await mediator.Send(new GetPreviousSongQuery(user.UserId, source ?? "", songId ?? ""), cancellationToken));

    /// <summary>A song of the queue again with a fresh link, counted as no new play.</summary>
    [HttpGet("songs/{songId}")]
    [Authorize]
    public async Task<IActionResult> Song([FromCurrentUser] User user, string songId, [FromQuery] string? source,
        CancellationToken cancellationToken)
        => this.ToActionResult(await mediator.Send(new GetPlayQueueSongQuery(user.UserId, source ?? "", songId), cancellationToken));
}
