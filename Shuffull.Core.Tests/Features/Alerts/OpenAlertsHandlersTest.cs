using Microsoft.EntityFrameworkCore;
using Nut.Results;
using Shuffull.Core.Features.Alerts.GetOpenAlerts;
using Shuffull.Core.Features.Alerts.PickUpAlert;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Features.Alerts;

/// <summary>What the desktop's poller sees and records: which alerts are open for a thread, and what a pick-up changes.</summary>
public sealed class OpenAlertsHandlersTest : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
    private readonly DatabaseFixture _database = new();

    public void Dispose() => _database.Dispose();

    private void Seed(string key, Action<AlertState> set)
    {
        var state = AlertState.Create(key);
        set(state);
        _database.Context.AlertStates.Add(state);
        _database.Context.SaveChanges();
    }

    private void SeedWaiting(string key, int level = 1, DateTime? since = null) =>
        Seed(key, s => s.Held(level, $"{key} broke", $"{key} body", since ?? Now));

    private async Task<IReadOnlyList<OpenAlert>> OpenAsync() =>
        (await new GetOpenAlertsHandler(_database.CreateContext()).Handle(new GetOpenAlertsQuery(), CancellationToken.None)).Get().Alerts;

    private async Task<bool> PickUpAsync(string key, int level) =>
        (await new PickUpAlertHandler(_database.CreateContext(), new ManualTimeProvider(Now))
            .Handle(new PickUpAlertCommand(key, level), CancellationToken.None)).Get().PickedUp;

    private Task<AlertState> StateAsync(string key) => _database.CreateContext().AlertStates.SingleAsync(s => s.Key == key, CancellationToken.None);

    [Fact]
    public async Task GetOpen_WaitingAndEmailedAlerts_ListsOldestFirst()
    {
        SeedWaiting("x:new");
        Seed("x:emailed", s => s.Notified(2, "Old", "old body", Now.AddDays(-3)));

        var open = await OpenAsync();

        Assert.Equal(["x:emailed", "x:new"], open.Select(a => a.Key));
        Assert.Equal(new OpenAlert("x:emailed", 2, "Old", "old body", Now.AddDays(-3)), open[0]);
    }

    [Fact]
    public async Task GetOpen_ClearingResolvedOrUnseenAlerts_LeavesThemOut()
    {
        Seed("x:clearing", s => { s.Held(1, "Clearing", "body", Now); s.StartedClearing(Now); });
        Seed("x:resolved", s => { s.Held(1, "Over", "body", Now); s.Resolved(Now, emailed: false); });
        // A row from before Body existed: there is nothing to give a thread until the monitor's next run fills it in.
        Seed("x:unseen", s => s.Notified(1, "Old row", null!, Now));

        Assert.Empty(await OpenAsync());
    }

    [Fact]
    public async Task PickUp_AtTheCurrentLevel_ClosesTheAlertAndEndsTheWait()
    {
        SeedWaiting("x:a");
        SeedWaiting("x:b");

        Assert.True(await PickUpAsync("x:a", 1));

        Assert.Equal("x:b", Assert.Single(await OpenAsync()).Key);
        var state = await StateAsync("x:a");
        Assert.True(state.IsPickedUp);
        Assert.Null(state.WaitingSinceUtc);
        Assert.Equal(Now, state.PickedUpAtUtc);
        Assert.NotNull((await StateAsync("x:b")).WaitingSinceUtc);
    }

    [Fact]
    public async Task PickUp_AfterTheAlertGotWorse_LeavesItOpenAndWaiting()
    {
        SeedWaiting("x:a", level: 2);

        Assert.True(await PickUpAsync("x:a", 1));

        Assert.Equal(2, Assert.Single(await OpenAsync()).Level);
        Assert.Equal(Now, (await StateAsync("x:a")).WaitingSinceUtc);
    }

    [Fact]
    public async Task PickUp_ResolvedOrUnknownAlert_RecordsNothing()
    {
        Seed("x:resolved", s => { s.Held(1, "Over", "body", Now); s.Resolved(Now, emailed: false); });

        Assert.False(await PickUpAsync("x:resolved", 1));
        Assert.False(await PickUpAsync("x:nothing", 1));
        Assert.Equal(0, (await StateAsync("x:resolved")).PickedUpLevel);
    }

    [Theory]
    [InlineData("", 1, false)]
    [InlineData("x:a", 0, false)]
    [InlineData("x:a", 1, true)]
    public void PickUpValidator_NeedsAKeyAndALevel(string key, int level, bool valid) =>
        Assert.Equal(valid, new PickUpAlertValidator().Validate(new PickUpAlertCommand(key, level)).IsValid);
}
