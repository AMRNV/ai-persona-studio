using PersonaStudio.Infrastructure.Generation;

namespace PersonaStudio.Worker;

/// <summary>
/// Runs the generation pipeline (PRD §7.4): starts requested items, collects finished GPU jobs, and
/// purges files of rejected images after 30 days. GPU and LLM credentials only live in the worker.
/// </summary>
public sealed class GenerationWorker(
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<GenerationWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastPurge = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var pipeline = scope.ServiceProvider.GetRequiredService<GenerationPipeline>();
                var started = await pipeline.StartRequestedAsync(10, stoppingToken);
                var polled = await pipeline.PollAsync(stoppingToken);
                if (started + polled > 0)
                {
                    logger.LogInformation("Generation: {Started} started, {Polled} runs checked.", started, polled);
                }

                if (time.GetUtcNow() - lastPurge > PurgeInterval)
                {
                    var purged = await pipeline.PurgeRejectedFilesAsync(stoppingToken);
                    lastPurge = time.GetUtcNow();
                    if (purged > 0)
                    {
                        logger.LogInformation("Deleted {Count} rejected image files past retention.", purged);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Generation loop failed; will retry next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
