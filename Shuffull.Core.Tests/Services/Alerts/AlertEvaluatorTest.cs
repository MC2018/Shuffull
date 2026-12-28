using Shuffull.Core.Models.Database;
using Shuffull.Core.Alerts;
using Shuffull.Core.Services.Alerts;

namespace Shuffull.Core.Tests.Services.Alerts;

/// <summary>
/// Every transition of one alert key: what is recorded vs. what the check sees now. An agent thread gets the first go at
/// a problem (Shuffull#168); the user is emailed only when no thread takes it in time.
/// </summary>
public class AlertEvaluatorTest
{
    private static readonly DateTime Now = new(2026, 10, 27, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan ResolveAfter = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan PickupWindow = TimeSpan.FromHours(1);

    private static AlertFinding Finding(int level = 1, string subject = "Broken", TimeSpan? remind = null, string body = "body")
        => new("x:y", level, subject, body, remind);

    /// <summary>Emailed, and no thread has it.</summary>
    private static AlertState Firing(int level = 1, string subject = "Broken", DateTime? notified = null)
    {
        var state = AlertState.Create("x:y");
        state.Notified(level, subject, "body", notified ?? Now.AddHours(-1));
        return state;
    }

    /// <summary>Waiting for a thread, not emailed.</summary>
    private static AlertState Waiting(int level = 1, DateTime? since = null)
    {
        var state = AlertState.Create("x:y");
        state.Held(level, "Broken", "body", since ?? Now.AddMinutes(-5));
        return state;
    }

    /// <summary>What <c>PickUpAlertHandler</c> writes, without a database.</summary>
    private static AlertState PickedUp(AlertState state, int level = 1)
    {
        typeof(AlertState).GetProperty(nameof(AlertState.PickedUpLevel))!.SetValue(state, level);
        if (level >= state.Level)
        {
            typeof(AlertState).GetProperty(nameof(AlertState.WaitingSinceUtc))!.SetValue(state, null);
        }
        return state;
    }

    private static AlertDecisionKind Decide(AlertState? state, AlertFinding? finding, DateTime? now = null,
        TimeSpan? pickupWindow = null)
        => AlertEvaluator.Decide(state, finding, now ?? Now, ResolveAfter, pickupWindow ?? PickupWindow);

    [Fact]
    public void NewFinding_WaitsForAThread() => Assert.Equal(AlertDecisionKind.Hold, Decide(null, Finding()));

    [Fact]
    public void NewFinding_WithNoWindow_FiresAtOnce()
        => Assert.Equal(AlertDecisionKind.Fire, Decide(null, Finding(), pickupWindow: TimeSpan.Zero));

    [Fact]
    public void FindingOnAResolvedKey_IsNew()
    {
        var state = Firing();
        state.Resolved(Now.AddMinutes(-5), emailed: true);
        Assert.Equal(AlertDecisionKind.Hold, Decide(state, Finding()));
        Assert.Equal(AlertDecisionKind.Fire, Decide(state, Finding(), pickupWindow: TimeSpan.Zero));
    }

    [Fact]
    public void NotPickedUpInTime_Fires()
    {
        var state = Waiting(since: Now);
        Assert.Equal(AlertDecisionKind.None, Decide(state, Finding(), Now.AddMinutes(59)));
        Assert.Equal(AlertDecisionKind.Fire, Decide(state, Finding(), Now.AddMinutes(60)));
    }

    [Fact]
    public void HigherLevelWhileWaiting_DoesNotRestartTheWait()
    {
        var state = Waiting(since: Now);
        Assert.Equal(AlertDecisionKind.Update, Decide(state, Finding(level: 2), Now.AddMinutes(30)));

        state.StillFiring(2, "Broken", "body");
        Assert.Equal(AlertDecisionKind.Fire, Decide(state, Finding(level: 2), Now.AddMinutes(60)));
    }

    [Fact]
    public void PickedUp_SendsNothingMore()
    {
        var daily = Finding(remind: TimeSpan.FromDays(1));
        Assert.Equal(AlertDecisionKind.None, Decide(PickedUp(Waiting()), daily, Now.AddDays(30)));
        Assert.Equal(AlertDecisionKind.None, Decide(PickedUp(Firing()), daily, Now.AddDays(30)));
    }

    [Fact]
    public void PickedUpThenWorse_WaitsForAThreadAgain()
    {
        Assert.Equal(AlertDecisionKind.Hold, Decide(PickedUp(Waiting()), Finding(level: 2)));
        Assert.Equal(AlertDecisionKind.Hold, Decide(PickedUp(Firing()), Finding(level: 2)));

        var state = PickedUp(Waiting());
        state.Held(2, "Broken", "body", Now);
        Assert.Equal(AlertDecisionKind.None, Decide(state, Finding(level: 2), Now.AddMinutes(59)));
        Assert.Equal(AlertDecisionKind.Fire, Decide(state, Finding(level: 2), Now.AddMinutes(60)));
    }

    [Fact]
    public void PickedUpThenWorseThenBackDown_TheNextRiseWaitsItsOwnHour()
    {
        var state = PickedUp(Waiting());
        state.Held(2, "Broken", "body", Now);
        state.StillFiring(1, "Broken", "body");

        Assert.Equal(AlertDecisionKind.Hold, Decide(state, Finding(level: 2), Now.AddHours(5)));
    }

    [Fact]
    public void PickedUpWithNoWindow_StopsTheRemindersToo()
    {
        var state = PickedUp(Firing());
        Assert.Equal(AlertDecisionKind.None,
            Decide(state, Finding(remind: TimeSpan.FromDays(1)), Now.AddDays(3), pickupWindow: TimeSpan.Zero));
        Assert.Equal(AlertDecisionKind.Escalate, Decide(state, Finding(level: 2), pickupWindow: TimeSpan.Zero));
    }

    [Fact]
    public void PickedUpAtAnOldLevel_KeepsWaitingForTheNewOne()
    {
        var state = PickedUp(Waiting(level: 2, since: Now), level: 1);
        Assert.Equal(AlertDecisionKind.Fire, Decide(state, Finding(level: 2), Now.AddMinutes(60)));
    }

    [Fact]
    public void APickUp_DoesNotCarryOverToTheNextTimeItFires()
    {
        var state = PickedUp(Waiting());
        state.Resolved(Now, emailed: false);
        PickedUp(state); // one recorded while the monitor was resolving it
        Assert.Equal(AlertDecisionKind.Hold, Decide(state, Finding()));

        state.Held(1, "Broken", "body", Now);
        Assert.False(state.IsPickedUp);
        Assert.Equal(AlertDecisionKind.Fire, Decide(state, Finding(), Now.AddHours(1)));
    }

    [Fact]
    public void ClearedWithoutAnEmailOrWithAThread_ClosesQuietly()
    {
        foreach (var state in new[] { Waiting(), PickedUp(Waiting()), PickedUp(Firing()) })
        {
            state.StartedClearing(Now);
            Assert.Equal(AlertDecisionKind.ResolveQuietly, Decide(state, null, Now.AddMinutes(15)));
        }
    }

    [Fact]
    public void SameLevelAndSubject_SendsNothing() => Assert.Equal(AlertDecisionKind.None, Decide(Firing(), Finding()));

    [Fact]
    public void HigherLevel_Escalates() => Assert.Equal(AlertDecisionKind.Escalate, Decide(Firing(level: 1), Finding(level: 2)));

    [Fact]
    public void LowerLevel_UpdatesQuietly() => Assert.Equal(AlertDecisionKind.Update, Decide(Firing(level: 2), Finding(level: 1)));

    [Fact]
    public void ChangedWording_UpdatesQuietly()
    {
        Assert.Equal(AlertDecisionKind.Update, Decide(Firing(subject: "3 broken"), Finding(subject: "4 broken")));
        Assert.Equal(AlertDecisionKind.Update, Decide(Waiting(), Finding(body: "a newer error")));
    }

    [Fact]
    public void ReminderDue_Reminds()
        => Assert.Equal(AlertDecisionKind.Remind,
            Decide(Firing(notified: Now.AddDays(-1)), Finding(remind: TimeSpan.FromDays(1))));

    [Fact]
    public void ReminderNotYetDue_SendsNothing()
        => Assert.Equal(AlertDecisionKind.None,
            Decide(Firing(notified: Now.AddHours(-23)), Finding(remind: TimeSpan.FromDays(1))));

    [Fact]
    public void NoReminderSet_NeverReminds()
        => Assert.Equal(AlertDecisionKind.None, Decide(Firing(notified: Now.AddDays(-30)), Finding()));

    [Fact]
    public void FindingGone_StartsClearing_ThenResolvesAfterTheWindow()
    {
        var state = Firing();
        Assert.Equal(AlertDecisionKind.StartClearing, Decide(state, null));

        state.StartedClearing(Now);
        Assert.Equal(AlertDecisionKind.None, Decide(state, null, Now.AddMinutes(14)));
        Assert.Equal(AlertDecisionKind.Resolve, Decide(state, null, Now.AddMinutes(15)));
    }

    [Fact]
    public void FindingBackWhileClearing_CancelsTheResolveWithoutANewEmail()
    {
        var state = Firing();
        state.StartedClearing(Now.AddMinutes(-10));

        Assert.Equal(AlertDecisionKind.Update, Decide(state, Finding()));
        state.StillFiring(1, "Broken", "body");
        Assert.Null(state.ClearSinceUtc);
        // The clear timer starts over, so it can't resolve off the earlier, interrupted clear.
        Assert.Equal(AlertDecisionKind.StartClearing, Decide(state, null, Now.AddHours(1)));
    }

    [Fact]
    public void NothingFiringAndNoFinding_DoesNothing()
    {
        Assert.Equal(AlertDecisionKind.None, Decide(null, null));
        var resolved = Firing();
        resolved.Resolved(Now, emailed: true);
        Assert.Equal(AlertDecisionKind.None, Decide(resolved, null));
    }
}
