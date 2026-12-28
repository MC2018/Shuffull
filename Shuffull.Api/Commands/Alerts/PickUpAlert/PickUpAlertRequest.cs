namespace Shuffull.Api.Commands.Alerts.PickUpAlert;

/// <summary>Request body for picking an alert up: its key and the level it was listed at.</summary>
public record PickUpAlertRequest(string Key, int Level);
