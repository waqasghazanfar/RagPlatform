using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Hosted background service that runs the ingestion runner on a configurable
/// poll interval, with retry/backoff for transient failures.
/// </summary>
public sealed class IngestionBackgroundService : BackgroundService
{
    private readonly IIngestionRunner _runner;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionBackgroundService> _logger;

    public IngestionBackgroundService(
        IIngestionRunner runner,
        IOptions<IngestionOptions> options,
        ILogger<IngestionBackgroundService> logger)
    {
        _runner = runner;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Ingestion worker started. Poll interval: {PollInterval}.", _options.PollInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunCycleAsync(stoppingToken).ConfigureAwait(false);

            try
            {
                await Task.Delay(_options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("Ingestion worker stopped.");
    }

    private async Task RunCycleAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Retry.ExecuteAsync(
                _runner.RunOnceAsync,
                _options.MaxAttempts,
                _options.RetryInitialDelay,
                _logger,
                stoppingToken).ConfigureAwait(false);

            _logger.LogInformation("Ingestion cycle completed.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ingestion cycle failed after {MaxAttempts} attempts.", _options.MaxAttempts);
        }
    }
}
