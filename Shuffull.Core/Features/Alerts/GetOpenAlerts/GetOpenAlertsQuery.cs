using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.Alerts.GetOpenAlerts;

/// <summary>
/// The alerts a thread should look into now, oldest first (Shuffull#168): firing, not already clearing, and
/// not picked up at the level they are at. The funnel lists its own alerts in the same shape (YoutubeFunnel#141), so one
/// poller reads both.
/// </summary>
public record GetOpenAlertsQuery : IRequest<Result<GetOpenAlertsResponse>>;
