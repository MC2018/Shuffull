using MediatR;
using Microsoft.AspNetCore.Mvc;
using Shuffull.Api.Commands.Alerts.PickUpAlert;
using Shuffull.Api.Extensions;
using Shuffull.Api.Tools.Authorization;
using Shuffull.Core.Features.Alerts.GetOpenAlerts;
using Shuffull.Core.Features.Alerts.PickUpAlert;

namespace Shuffull.Api.Controllers;

/// <summary>
/// Hands open alerts to agent threads (Shuffull#168). A timer on the user's desktop (the hub's
/// <c>scripts/desktop/alert-threads.py</c>) lists them, starts or messages a thread for each, then picks them up here,
/// which stops the emails. Behind the funnel's shared secret; the app never calls this.
/// </summary>
[ApiController]
[ProducerKey]
[Route("api/v1/alerts")]
public class AlertsController : ControllerBase
{
    private readonly IMediator _mediator;

    public AlertsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet("open")]
    public async Task<IActionResult> GetOpen(CancellationToken cancellationToken)
        => this.ToActionResult(await _mediator.Send(new GetOpenAlertsQuery(), cancellationToken));

    /// <summary>The key travels in the body: keys hold colons and user ids, which don't belong in a path.</summary>
    [HttpPost("pick-up")]
    public async Task<IActionResult> PickUp([FromBody] PickUpAlertRequest body, CancellationToken cancellationToken)
        => this.ToActionResult(await _mediator.Send(new PickUpAlertCommand(body.Key, body.Level), cancellationToken));
}
