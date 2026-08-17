using Microsoft.Extensions.Logging;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Simple retry helper with exponential backoff for transient failures (SQL,
/// Qdrant, Ollama). Deliberately dependency-free (no Polly) to keep the worker
/// lightweight.
/// </summary>
public static class Retry
{
    /// <summary>
    /// Executes <paramref name="action"/>, retrying on transient exceptions up to
    /// <paramref name="maxAttempts"/> times with an exponentially growing delay.
    /// Cancellation is not retried.
    /// </summary>
    public static async Task ExecuteAsync(
        Func<CancellationToken, Task> action,
        int maxAttempts,
        TimeSpan initialDelay,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var delay = initialDelay;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(ex, "Attempt {Attempt}/{MaxAttempts} failed. Retrying in {Delay}.", attempt, maxAttempts, delay);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * 2);
            }
        }
    }
}
