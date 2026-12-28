namespace Shuffull.Core.Features.Alerts.GetOpenAlerts;

public record GetOpenAlertsResponse(IReadOnlyList<OpenAlert> Alerts);

/// <summary><see cref="Level"/> goes back in the pick-up, so an alert that got worse in between still counts as open.</summary>
public record OpenAlert(string Key, int Level, string Subject, string Body, DateTime FiringSinceUtc);
