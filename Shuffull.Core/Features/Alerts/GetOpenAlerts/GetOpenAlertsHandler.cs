using MediatR;
using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Persistence;

namespace Shuffull.Core.Features.Alerts.GetOpenAlerts;

/// <summary>No catch: a database fault stays a 500, so the poller sees a failure rather than an empty list.</summary>
public class GetOpenAlertsHandler(ShuffullContext context) : IRequestHandler<GetOpenAlertsQuery, Result<GetOpenAlertsResponse>>
{
    public async Task<Result<GetOpenAlertsResponse>> Handle(GetOpenAlertsQuery request, CancellationToken cancellationToken)
    {
        // No body means the monitor hasn't looked at the row since the column was added; its next run fills it in.
        var alerts = await context.AlertStates.AsNoTracking()
            .Where(s => s.Level > s.PickedUpLevel && s.ClearSinceUtc == null && s.Body != null
                        && s.FiringSinceUtc != null)
            .OrderBy(s => s.FiringSinceUtc).ThenBy(s => s.Key)
            .Select(s => new OpenAlert(s.Key, s.Level, s.Subject, s.Body!, s.FiringSinceUtc!.Value))
            .ToListAsync(cancellationToken);

        return Result.Ok(new GetOpenAlertsResponse(alerts));
    }
}
