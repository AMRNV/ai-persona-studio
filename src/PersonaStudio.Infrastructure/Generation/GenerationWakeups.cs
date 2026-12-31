using Azure.Storage.Queues;
using Microsoft.Extensions.Logging;
using PersonaStudio.Application.Abstractions;

namespace PersonaStudio.Infrastructure.Generation;

/// <summary>
/// Wake signals through an Azure Storage queue: the web app sends one after requesting generation, and the idle
/// worker watches the queue (storage calls cost fractions of a cent) instead of the database. If the queue can't
/// be reached, the worker is told to check the database, so work is never stranded.
/// </summary>
public sealed class StorageQueueWakeup(QueueClient queue, TimeProvider time, ILogger<StorageQueueWakeup> logger) : IGenerationWakeup
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);
    private bool _exists;

    public async Task SignalAsync(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureQueueAsync(cancellationToken);
            await queue.SendMessageAsync("wake", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't signal the generation worker; it picks the request up at its next wake.");
        }
    }

    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var until = time.GetUtcNow() + timeout;
        while (true)
        {
            try
            {
                await EnsureQueueAsync(cancellationToken);
                var messages = (await queue.ReceiveMessagesAsync(32, TimeSpan.FromSeconds(30), cancellationToken)).Value;
                if (messages.Length > 0)
                {
                    foreach (var message in messages)
                    {
                        await queue.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancellationToken);
                    }

                    return true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Wake queue unreachable; checking the database instead.");
                return true;
            }

            var left = until - time.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            await Task.Delay(left < PollInterval ? left : PollInterval, time, cancellationToken);
        }
    }

    private async Task EnsureQueueAsync(CancellationToken cancellationToken)
    {
        if (!_exists)
        {
            await queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
            _exists = true;
        }
    }
}

/// <summary>No wake channel (demo mode, tests): the worker checks the database every interval, as before.</summary>
public sealed class PollingWakeup(TimeProvider time) : IGenerationWakeup
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    public Task SignalAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        await Task.Delay(timeout < Interval ? timeout : Interval, time, cancellationToken);
        return true;
    }
}
