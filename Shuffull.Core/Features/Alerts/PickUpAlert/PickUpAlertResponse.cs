namespace Shuffull.Core.Features.Alerts.PickUpAlert;

/// <summary><see cref="PickedUp"/> is false when the alert had already resolved, so there was nothing to record.</summary>
public record PickUpAlertResponse(string Key, bool PickedUp);
