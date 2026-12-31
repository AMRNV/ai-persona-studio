using Microsoft.EntityFrameworkCore;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Worker;

/// <summary>
/// Ends expired protection locks and new-fan periods (PRD §10). It can only ever apply the Safety assembly's
/// rules, never clear a protection early. It runs at most hourly and only while the database is awake for other
/// work, so it never keeps an idle database from pausing; a lock can end late (still protected), never early.
/// After <see cref="MaxGap"/> without a run it runs anyway.
/// </summary>
public sealed class StandingRefreshService(
    IServiceScopeFactory scopes,
    WellbeingPolicyEngine policy,
    DatabaseActivity activity,
    TimeProvider time,
    ILogger<StandingRefreshService> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MinGap = TimeSpan.FromHours(1);
    private static readonly TimeSpan AwakeWindow = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxGap = TimeSpan.FromDays(7);

    private DateTimeOffset _lastRun = DateTimeOffset.MinValue;

    internal static bool IsDue(DateTimeOffset now, DateTimeOffset lastRun, DateTimeOffset lastActive) =>
        now - lastRun >= MaxGap || (now - lastRun >= MinGap && now - lastActive <= AwakeWindow);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick, time);
        do
        {
            var now = time.GetUtcNow();
            if (!IsDue(now, _lastRun, activity.LastActiveAt))
            {
                continue;
            }

            try
            {
                await RefreshAsync(stoppingToken);
                _lastRun = now;
                activity.Touch(now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Standing refresh failed; will retry next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PersonaStudioDbContext>();

        var candidates = await db.Persons
            .Where(p => p.Standing == FanStanding.Protected || p.Standing == FanStanding.Returning || p.Standing == FanStanding.New)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var person in candidates)
        {
            var change = policy.Standing.Refresh(person);
            if (change.Changed)
            {
                changed++;
                db.AuditEvents.Add(AuditEvent.Create(time.GetUtcNow(), AuditCategory.Protection, $"standing-{change.From}-to-{change.To}", "worker", nameof(Person), person.Id));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Standing refresh: {Checked} checked, {Changed} changed.", candidates.Count, changed);
    }
}
