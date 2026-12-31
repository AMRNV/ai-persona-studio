namespace PersonaStudio.Application.Abstractions;

/// <summary>
/// Wakes the generation worker without touching the database, so the serverless database can auto-pause while
/// nothing is being generated (it stays awake for as long as anything queries it).
/// </summary>
public interface IGenerationWakeup
{
    /// <summary>Tells the worker there's generation work. Doesn't throw: a lost signal only delays the work.</summary>
    Task SignalAsync(CancellationToken cancellationToken);

    /// <summary>Waits up to <paramref name="timeout"/> for a signal and consumes it. True when one arrived.</summary>
    Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken);
}
