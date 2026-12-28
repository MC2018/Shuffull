using System.ComponentModel.DataAnnotations;

namespace Shuffull.Core.Models.Database;

/// <summary>
/// One alert key: what is wrong now, whether an agent thread has picked it up, and what was last emailed. Without
/// this row a restart would re-send every open alert. A row with <see cref="Level"/> 0 is a resolved alert, kept for
/// its history.
///
/// <para>An alert waits for a thread first (<see cref="WaitingSinceUtc"/>) and is emailed only if none picks it up in time
/// (Shuffull#168).</para>
/// </summary>
public class AlertState
{
    public const int MaxKeyLength = 160;
    public const int MaxSubjectLength = 300;

    [Key, MaxLength(MaxKeyLength)]
    public string Key { get; private set; } = null!;

    /// <summary>0 when clear; otherwise how bad it is now (higher is worse).</summary>
    public int Level { get; private set; }

    [MaxLength(MaxSubjectLength)]
    public string Subject { get; private set; } = string.Empty;

    /// <summary>The finding's full text, for the thread that picks this up. Null until the monitor has seen the alert
    /// since this column was added.</summary>
    public string? Body { get; private set; }

    public DateTime? FiringSinceUtc { get; private set; }

    /// <summary>Since when it has waited for a thread without being emailed. Null once it was picked up or emailed.</summary>
    public DateTime? WaitingSinceUtc { get; private set; }

    /// <summary>The level a thread picked it up at; 0 when none has. A rise past this needs picking up again.</summary>
    public int PickedUpLevel { get; private set; }

    public DateTime? PickedUpAtUtc { get; private set; }

    public DateTime? LastNotifiedUtc { get; private set; }

    /// <summary>When the check first stopped reporting this alert. It resolves only after staying clear a while, so
    /// a flapping check doesn't send a resolve and a new alert every few minutes.</summary>
    public DateTime? ClearSinceUtc { get; private set; }

    public DateTime? ResolvedAtUtc { get; private set; }

    private AlertState()
    {
    }

    public static AlertState Create(string key) => new() { Key = key };

    public bool IsFiring => Level > 0;

    /// <summary>A thread has it, at the level it is at now.</summary>
    public bool IsPickedUp => IsFiring && PickedUpLevel >= Level;

    /// <summary>The user got an email about this run of the alert.</summary>
    public bool WasEmailed => FiringSinceUtc is { } since && LastNotifiedUtc >= since;

    /// <summary>The alert started or got worse, and waits for a thread to pick it up. No email went out.</summary>
    public void Held(int level, string subject, string body, DateTime nowUtc)
    {
        StartIfNew(nowUtc);
        WaitingSinceUtc ??= nowUtc;
        StillFiring(level, subject, body);
    }

    /// <summary>The alert started, got worse, was reminded, or waited too long for a thread: the email for it went out.</summary>
    public void Notified(int level, string subject, string body, DateTime nowUtc)
    {
        StartIfNew(nowUtc);
        WaitingSinceUtc = null;
        LastNotifiedUtc = nowUtc;
        StillFiring(level, subject, body);
    }

    /// <summary>Still firing, with nothing to send: the same or lower level, new wording, or back after clearing.</summary>
    public void StillFiring(int level, string subject, string body)
    {
        Level = level;
        Subject = Truncate(subject);
        Body = body;
        ClearSinceUtc = null;
        if (IsPickedUp)
        {
            // Back to a level a thread has: a later rise waits its own full time.
            WaitingSinceUtc = null;
        }
    }

    /// <summary>The pick-up is reset here as well as on resolve: one can be recorded while the monitor is resolving, and
    /// must not carry over to the next time the alert fires.</summary>
    private void StartIfNew(DateTime nowUtc)
    {
        if (IsFiring)
        {
            return;
        }

        FiringSinceUtc = nowUtc;
        WaitingSinceUtc = null;
        PickedUpLevel = 0;
        PickedUpAtUtc = null;
        ResolvedAtUtc = null;
    }

    public void StartedClearing(DateTime nowUtc) => ClearSinceUtc ??= nowUtc;

    /// <summary>It stayed clear. <paramref name="emailed"/> says whether a resolve email went out.</summary>
    public void Resolved(DateTime nowUtc, bool emailed)
    {
        Level = 0;
        FiringSinceUtc = null;
        ClearSinceUtc = null;
        WaitingSinceUtc = null;
        PickedUpLevel = 0;
        PickedUpAtUtc = null;
        ResolvedAtUtc = nowUtc;
        if (emailed)
        {
            LastNotifiedUtc = nowUtc;
        }
    }

    private static string Truncate(string value) => value.Length <= MaxSubjectLength ? value : value[..MaxSubjectLength];
}
