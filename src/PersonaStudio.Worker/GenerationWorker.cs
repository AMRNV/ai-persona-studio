using PersonaStudio.Application.Abstractions;
using PersonaStudio.Infrastructure.Generation;

namespace PersonaStudio.Worker;

/// <summary>
/// Runs the generation pipeline (PRD §7.4): starts requested items, collects finished GPU jobs, and
/// purges files of rejected images after 30 days. GPU and LLM credentials only live in the worker.
/// While items are queued or GPU jobs are out it checks the database every 20 seconds; when there's nothing
/// left it waits on the wake signal instead, so the database can auto-pause until someone requests generation.
/// </summary>
public sealed class GenerationWorker(
    IServiceScopeFactory scopes,
    IGenerationWakeup wakeup,
    DatabaseActivity activity,
    TimeProvider time,
    ILogger<GenerationWorker> logger) : BackgroundService
{
    public static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan IdleWait = TimeSpan.FromHours(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(6);

    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var busy = true; // look once at start-up: work may have been requested while the worker was down
        var backoff = BusyInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!busy && !await wakeup.WaitAsync(IdleWait, stoppingToken))
            {
                continue;
            }

            try
            {
                busy = await RunOnceAsync(stoppingToken);
                backoff = BusyInterval;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A database that's resuming, or paused at its free limit: retry, more slowly each time.
                logger.LogError(ex, "Generation loop failed; retrying in {Delay}.", backoff);
                await Task.Delay(backoff, time, stoppingToken);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
                busy = true;
                continue;
            }

            if (busy)
            {
                await Task.Delay(BusyInterval, time, stoppingToken);
            }
        }
    }

    /// <summary>One pass over the database. True while there's work in progress (check again soon).</summary>
    internal async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var pipeline = scope.ServiceProvider.GetRequiredService<GenerationPipeline>();
        var started = await pipeline.StartRequestedAsync(10, cancellationToken);
        var polled = await pipeline.PollAsync(cancellationToken);
        activity.Touch(time.GetUtcNow());
        if (started + polled > 0)
        {
            logger.LogInformation("Generation: {Started} started, {Polled} runs checked.", started, polled);
        }

        if (time.GetUtcNow() - _lastPurge > PurgeInterval)
        {
            var purged = await pipeline.PurgeRejectedFilesAsync(cancellationToken);
            _lastPurge = time.GetUtcNow();
            if (purged > 0)
            {
                logger.LogInformation("Deleted {Count} rejected image files past retention.", purged);
            }
        }

        return started + polled > 0;
    }
}
