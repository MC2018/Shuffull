using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.Alerts.PickUpAlert;

/// <summary>No catch: a database fault stays a 500, so the poller retries rather than taking it as recorded.</summary>
public class PickUpAlertHandler(ShuffullContext context, TimeProvider timeProvider)
    : IRequestHandler<PickUpAlertCommand, Result<PickUpAlertResponse>>
{
    public async Task<Result<PickUpAlertResponse>> Handle(PickUpAlertCommand request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        // One UPDATE rather than load-and-save: the monitor may be writing the same row, and each must keep the other's
        // columns. The wait ends only if the thread was given the level the alert is at now.
        var updated = await context.AlertStates
            .Where(s => s.Key == request.Key && s.Level > 0)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.PickedUpLevel, request.Level)
                .SetProperty(s => s.PickedUpAtUtc, now)
                .SetProperty(s => s.WaitingSinceUtc, s => s.Level > request.Level ? s.WaitingSinceUtc : null), cancellationToken);

        return Result.Ok(new PickUpAlertResponse(request.Key, updated > 0));
    }
}
