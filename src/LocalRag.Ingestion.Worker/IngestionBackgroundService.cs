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
    private readonly WorkerActivity _activity;
    private readonly TimeProvider _time;

    public IngestionBackgroundService(
        IIngestionRunner runner,
        IOptions<IngestionOptions> options,
        ILogger<IngestionBackgroundService> logger,
        WorkerActivity? activity = null,
        TimeProvider? time = null)
    {
        _runner = runner;
        _options = options.Value;
        _logger = logger;
        _activity = activity ?? new WorkerActivity();
        _time = time ?? TimeProvider.System;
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
            _activity.CycleStarted();
            await Retry.ExecuteAsync(
                _runner.RunOnceAsync,
                _options.MaxAttempts,
                _options.RetryInitialDelay,
                _logger,
                stoppingToken).ConfigureAwait(false);

            _activity.CycleCompleted(_time.GetUtcNow() + _options.PollInterval);
            _logger.LogInformation("Ingestion cycle completed.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _activity.CycleFailed(ex, _time.GetUtcNow() + _options.PollInterval);
            _logger.LogError(ex, "Ingestion cycle failed after {MaxAttempts} attempts.", _options.MaxAttempts);
        }
    }
}
