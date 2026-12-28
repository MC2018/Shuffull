using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Nut.Results;
using Shuffull.Api.Configuration;
using Shuffull.Api.Services.Alerts;
using Shuffull.Core.Alerts.Checks;
using Shuffull.Core.Features.Alerts.PickUpAlert;
using Shuffull.Core.Models.Database;
using Shuffull.Core.Models.Enums;
using Shuffull.Core.Persistence;
using Shuffull.Core.Services.Alerts;
using Shuffull.Core.Tests.Infrastructure;

namespace Shuffull.Core.Tests.Services.Alerts;

/// <summary>
/// One monitor run end to end over a real database: an alert emails once, isn't re-sent by later runs, survives a
/// failed send (retried next run), and is left alone when its check can't run. Most of these send at once
/// (<c>PickupWindow</c> zero); the last few cover the hour an alert waits for an agent thread (Shuffull#168).
/// </summary>
public class AlertMonitorTest : IDisposable
{
    private static readonly DateTime Start = new(2026, 10, 27, 12, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseFixture _database = new();
    private readonly FakeCheck _check = new();
    private readonly FakeMailer _mailer = new();
    private readonly RecordingHealthSignals _signals = new();
    private readonly ManualTimeProvider _clock = new(Start);
    private readonly IServiceScopeFactory _scopes;
    private readonly AlertMonitor _monitor;

    public AlertMonitorTest()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _database.CreateContext());
        services.AddScoped<IAlertCheck>(_ => _check);
        services.AddScoped<IAlertMailer>(_ => _mailer);
        _scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _monitor = Monitor(_scopes, new AlertsConfiguration { SubjectPrefix = "[Shuffull]", PickupWindow = TimeSpan.Zero });
    }

    private AlertMonitor Monitor(IServiceScopeFactory scopes, AlertsConfiguration config)
        => new(scopes, _signals, config, _clock, NullLogger<AlertMonitor>.Instance);

    public void Dispose()
    {
        _database.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class FakeCheck : IAlertCheck
    {
        public List<AlertFinding> Findings { get; } = [];
        public bool Fail { get; set; }
        public string KeyPrefix => "fake";

        public Task<Result<IReadOnlyList<AlertFinding>>> EvaluateAsync(DateTime nowUtc, CancellationToken cancellationToken)
            => Task.FromResult(Fail
                ? Result.Error<IReadOnlyList<AlertFinding>>("database unavailable")
                : Result.Ok<IReadOnlyList<AlertFinding>>(Findings.ToList()));
    }

    private sealed class FakeMailer : IAlertMailer
    {
        public List<string> Sent { get; } = [];
        public List<string> Bodies { get; } = [];
        public bool Fail { get; set; }

        public Task<Result> SendAsync(string subject, string textBody, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                return Task.FromResult(Result.Error("Resend is down"));
            }

            Sent.Add(subject);
            Bodies.Add(textBody);
            return Task.FromResult(Result.Ok());
        }
    }

    private Task RunAsync(TimeSpan? after = null, AlertMonitor? monitor = null)
    {
        _clock.UtcNow += after ?? TimeSpan.Zero;
        return (monitor ?? _monitor).RunOnceAsync(CancellationToken.None);
    }

    private async Task<bool> PickUpAsync(string key, int level)
        => (await new PickUpAlertHandler(_database.CreateContext(), _clock)
            .Handle(new PickUpAlertCommand(key, level), CancellationToken.None)).Get().PickedUp;

    [Fact]
    public async Task NewAlert_EmailsOnce_AndLaterRunsStayQuiet()
    {
        _check.Findings.Add(new AlertFinding("fake:broken", 2, "Something broke", "details"));

        await RunAsync();
        await RunAsync(TimeSpan.FromMinutes(5));

        Assert.Equal(["[Shuffull] Something broke"], _mailer.Sent);
        var state = await _database.CreateContext().AlertStates.SingleAsync();
        Assert.Equal(2, state.Level);
        Assert.Equal(Start, state.FiringSinceUtc);
    }

    [Fact]
    public async Task ClearedAlert_ResolvesOnlyAfterStayingClear()
    {
        _check.Findings.Add(new AlertFinding("fake:broken", 2, "Something broke", "details"));
        await RunAsync();

        _check.Findings.Clear();
        await RunAsync(TimeSpan.FromMinutes(5));
        await RunAsync(TimeSpan.FromMinutes(5));
        Assert.Single(_mailer.Sent);

        await RunAsync(TimeSpan.FromMinutes(15));
        Assert.Equal("[Shuffull] Resolved: Something broke", _mailer.Sent[^1]);
        Assert.Equal(0, (await _database.CreateContext().AlertStates.SingleAsync()).Level);
    }

    [Fact]
    public async Task FailedSend_IsRetriedNextRun()
    {
        _check.Findings.Add(new AlertFinding("fake:broken", 2, "Something broke", "details"));
        _mailer.Fail = true;
        await RunAsync();
        Assert.Empty(_mailer.Sent);

        _mailer.Fail = false;
        await RunAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(["[Shuffull] Something broke"], _mailer.Sent);
    }

    [Fact]
    public async Task CheckThatCantRun_LeavesItsAlertsOpen_AndRecordsWhy()
    {
        _check.Findings.Add(new AlertFinding("fake:broken", 2, "Something broke", "details"));
        await RunAsync();

        _check.Fail = true;
        await RunAsync(TimeSpan.FromHours(2));

        Assert.Single(_mailer.Sent); // no resolve
        Assert.Equal(2, (await _database.CreateContext().AlertStates.SingleAsync()).Level);
        var (key, error) = Assert.Single(_signals.Failures);
        Assert.Equal("monitor:fake", key);
        Assert.Contains("database unavailable", error);
    }

    [Fact]
    public async Task EscalationEmailsAgain()
    {
        _check.Findings.Add(new AlertFinding("fake:broken", 1, "Getting worse", "details"));
        await RunAsync();

        _check.Findings[0] = new AlertFinding("fake:broken", 2, "Now broken", "details");
        await RunAsync(TimeSpan.FromMinutes(5));

        Assert.Equal(["[Shuffull] Getting worse", "[Shuffull] Now broken"], _mailer.Sent);
    }

    [Fact]
    public async Task KeyOutsideTheChecksPrefix_IsIgnored()
    {
        _check.Findings.Add(new AlertFinding("other:broken", 2, "Not mine", "details"));

        await RunAsync();

        Assert.Empty(_mailer.Sent);
        Assert.Empty(await _database.CreateContext().AlertStates.ToListAsync());
    }

    [Fact]
    public async Task SongRequestBacklog_EmailsOnce_WhileTheQueueGrows()
    {
        // The real check through the monitor: a stable key and subject, so a growing queue doesn't re-send.
        var services = new ServiceCollection();
        services.AddScoped(_ => _database.CreateContext());
        services.AddScoped<IAlertCheck>(sp => new SongRequestBacklogCheck(sp.GetRequiredService<ShuffullContext>(), Start.AddDays(-1)));
        services.AddScoped<IAlertMailer>(_ => _mailer);
        var monitor = Monitor(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new AlertsConfiguration { SubjectPrefix = "[Shuffull]", PickupWindow = TimeSpan.Zero });

        for (var run = 0; run < 4; run++)
        {
            _database.Context.SongRequests.Add(new SongRequest
            {
                SongRequestId = $"request-{run}",
                UserId = "user",
                ExternalSongId = $"yt-{run}",
                Title = "Everybody Wants You",
                TargetPlaylistName = "Requests · week of 2026-10-26",
                Status = SongRequestStatus.Pending,
                CreatedAt = _clock.UtcNow,
                UpdatedAt = _clock.UtcNow,
            });
            await _database.Context.SaveChangesAsync();
            await monitor.RunOnceAsync(CancellationToken.None);
            _clock.UtcNow += TimeSpan.FromMinutes(5);
        }

        Assert.Equal(["[Shuffull] The funnel stopped picking up song requests"], _mailer.Sent);
    }

    [Fact]
    public async Task AlertNoThreadPicksUp_IsEmailedAfterAnHour()
    {
        var monitor = Monitor(_scopes, new AlertsConfiguration());
        _check.Findings.Add(new AlertFinding("fake:broken", 1, "Something broke", "details"));

        await RunAsync(monitor: monitor);
        await RunAsync(TimeSpan.FromMinutes(55), monitor);
        Assert.Empty(_mailer.Sent);

        await RunAsync(TimeSpan.FromMinutes(5), monitor);
        await RunAsync(monitor: monitor);

        Assert.Equal(["[Shuffull] Something broke"], _mailer.Sent);
        Assert.Contains("First seen: 2026-10-27 12:00 UTC", _mailer.Bodies[0]);
        Assert.Contains("No agent thread picked this up within an hour", _mailer.Bodies[0]);
    }

    [Fact]
    public async Task AlertAThreadPicksUp_IsNeverEmailed()
    {
        var monitor = Monitor(_scopes, new AlertsConfiguration());
        _check.Findings.Add(new AlertFinding("fake:broken", 1, "Something broke", "details", TimeSpan.FromDays(1)));
        await RunAsync(monitor: monitor);
        Assert.True(await PickUpAsync("fake:broken", 1));

        await RunAsync(TimeSpan.FromDays(3), monitor);
        _check.Findings.Clear();
        await RunAsync(monitor: monitor);
        await RunAsync(TimeSpan.FromMinutes(20), monitor);

        Assert.Empty(_mailer.Sent);
        var state = await _database.CreateContext().AlertStates.SingleAsync();
        Assert.False(state.IsFiring);
        Assert.NotNull(state.ResolvedAtUtc);
    }

    [Fact]
    public async Task PickUpAfterTheEmail_StopsTheRemindersAndTheResolvedEmail()
    {
        var monitor = Monitor(_scopes, new AlertsConfiguration());
        _check.Findings.Add(new AlertFinding("fake:broken", 1, "Something broke", "details", TimeSpan.FromDays(1)));
        await RunAsync(monitor: monitor);
        await RunAsync(TimeSpan.FromHours(1), monitor);
        Assert.True(await PickUpAsync("fake:broken", 1));

        await RunAsync(TimeSpan.FromDays(3), monitor);
        _check.Findings.Clear();
        await RunAsync(monitor: monitor);
        await RunAsync(TimeSpan.FromMinutes(20), monitor);

        Assert.Single(_mailer.Sent);
    }
}
