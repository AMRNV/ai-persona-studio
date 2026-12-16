using Microsoft.EntityFrameworkCore;
using PersonaStudio.Domain.Audit;
using PersonaStudio.Domain.Fans;
using PersonaStudio.Infrastructure.Persistence;
using PersonaStudio.Safety.Policy;

namespace PersonaStudio.Worker;

/// <summary>
/// Ends expired protection locks and new-fan periods (PRD §10). Runs hourly; it can only ever apply the
/// Safety assembly's rules, never clear a protection early.
/// </summary>
public sealed class StandingRefreshService(
    IServiceScopeFactory scopes,
    WellbeingPolicyEngine policy,
    TimeProvider time,
    ILogger<StandingRefreshService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await RefreshAsync(stoppingToken);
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
