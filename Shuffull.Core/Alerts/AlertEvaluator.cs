using Shuffull.Core.Models.Database;
using Shuffull.Core.Services.Alerts;

namespace Shuffull.Core.Alerts;

public enum AlertDecisionKind
{
    /// <summary>Nothing to send or change.</summary>
    None,
    /// <summary>New, or worse than what a thread picked up: record it and wait for a thread, no email yet.</summary>
    Hold,
    /// <summary>Email it for the first time: no thread picked it up in time.</summary>
    Fire,
    /// <summary>It got worse after it was emailed: email it again.</summary>
    Escalate,
    /// <summary>Still going and a reminder is due: email it.</summary>
    Remind,
    /// <summary>Still going, nothing to email; record what it looks like now.</summary>
    Update,
    /// <summary>The check stopped reporting it: start the clear timer, no email yet.</summary>
    StartClearing,
    /// <summary>Clear for long enough: email that it's resolved.</summary>
    Resolve,
    /// <summary>Clear for long enough, and the user never heard of it or a thread has it: close it without an email.</summary>
    ResolveQuietly,
}

/// <summary>
/// Decides what one alert key needs this run, from what is recorded (<see cref="AlertState"/>) and what the check sees
/// now (<see cref="AlertFinding"/>). Pure, so every transition is unit-tested; the monitor does the sending.
///
/// <para>An alert waits <c>pickupWindow</c> for an agent thread and is emailed only if none takes it. Once one has, it
/// sends nothing more unless it gets worse, and that rise waits for a thread the same way. A window of zero emails every
/// alert at once.</para>
/// </summary>
public static class AlertEvaluator
{
    public static AlertDecisionKind Decide(AlertState? state, AlertFinding? finding, DateTime nowUtc, TimeSpan resolveAfter,
        TimeSpan pickupWindow)
    {
        var open = state is { IsFiring: true } ? state : null;
        if (finding == null)
        {
            return open == null ? AlertDecisionKind.None : DecideCleared(open, nowUtc, resolveAfter);
        }

        if (open == null)
        {
            return pickupWindow <= TimeSpan.Zero ? AlertDecisionKind.Fire : AlertDecisionKind.Hold;
        }

        var news = DecideNews(open, finding, nowUtc, pickupWindow);
        if (news != AlertDecisionKind.None)
        {
            return news;
        }

        return finding.Level != open.Level || finding.Subject != open.Subject || finding.Body != open.Body
               || open.ClearSinceUtc != null
            ? AlertDecisionKind.Update
            : AlertDecisionKind.None;
    }

    private static AlertDecisionKind DecideNews(AlertState open, AlertFinding finding, DateTime nowUtc, TimeSpan pickupWindow)
    {
        if (open.PickedUpLevel >= finding.Level)
        {
            return AlertDecisionKind.None;
        }

        return pickupWindow <= TimeSpan.Zero
            ? DecideEmail(open, finding, nowUtc)
            : DecideWaiting(open, finding, nowUtc, pickupWindow);
    }

    private static AlertDecisionKind DecideWaiting(AlertState open, AlertFinding finding, DateTime nowUtc, TimeSpan pickupWindow)
    {
        if (open.WaitingSinceUtc is { } waiting)
        {
            return nowUtc - waiting >= pickupWindow ? AlertDecisionKind.Fire : AlertDecisionKind.None;
        }

        // A thread had it and it got worse: that thread gets the same time to pick up the rise.
        return open.IsPickedUp ? AlertDecisionKind.Hold : DecideEmail(open, finding, nowUtc, notEmailed: AlertDecisionKind.Hold);
    }

    private static AlertDecisionKind DecideEmail(AlertState open, AlertFinding finding, DateTime nowUtc,
        AlertDecisionKind notEmailed = AlertDecisionKind.Fire)
    {
        if (!open.WasEmailed)
        {
            return notEmailed;
        }

        if (finding.Level > open.Level)
        {
            return AlertDecisionKind.Escalate;
        }

        return finding.RemindEvery is { } every && open.LastNotifiedUtc is { } sent && nowUtc - sent >= every
            ? AlertDecisionKind.Remind
            : AlertDecisionKind.None;
    }

    private static AlertDecisionKind DecideCleared(AlertState open, DateTime nowUtc, TimeSpan resolveAfter)
    {
        if (open.ClearSinceUtc is not { } clearSince)
        {
            return AlertDecisionKind.StartClearing;
        }

        if (nowUtc - clearSince < resolveAfter)
        {
            return AlertDecisionKind.None;
        }

        return open.WasEmailed && !open.IsPickedUp ? AlertDecisionKind.Resolve : AlertDecisionKind.ResolveQuietly;
    }
}
