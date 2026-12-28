using MediatR;
using Nut.Results;

namespace Shuffull.Core.Features.Alerts.PickUpAlert;

/// <summary>
/// An agent thread is looking into <see cref="Key"/>, so the user isn't emailed about it. <see cref="Level"/> is the one
/// the thread was given: if the alert is worse by now, it stays open and the rise is offered again.
/// </summary>
public record PickUpAlertCommand(string Key, int Level) : IRequest<Result<PickUpAlertResponse>>;
