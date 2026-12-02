using LocalRag.SyncState;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Publishes this worker's <see cref="WorkerActivity"/> to PostgreSQL on a fixed timer that is
/// independent of the ingestion loop, so the web UI keeps seeing a live heartbeat during long steps.
/// Failures are logged and never stop ingestion.
/// </summary>
public sealed class WorkerHeartbeatService : BackgroundService
{
    private readonly IIngestionWorkerStatusStore _store;
    private readonly WorkerActivity _activity;
    private readonly IngestionOptions _options;
    private readonly ILogger<WorkerHeartbeatService> _logger;
    private readonly TimeProvider _time;
    private readonly string _workerId = Guid.NewGuid().ToString("N");
    private readonly DateTimeOffset _startedUtc;
    private bool _publishFailing;

    public WorkerHeartbeatService(
        IIngestionWorkerStatusStore store,
        WorkerActivity activity,
        IOptions<IngestionOptions> options,
        ILogger<WorkerHeartbeatService> logger,
        TimeProvider? time = null)
    {
        _store = store;
        _activity = activity;
        _options = options.Value;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _startedUtc = _time.GetUtcNow();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RemoveRetiredWorkersAsync(stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(IngestionWorkerHeartbeat.PublishInterval, _time);
        do
        {
            await PublishAsync(_activity.Current, stoppingToken).ConfigureAwait(false);
        }
        while (await WaitForNextTickAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        _activity.Stopped();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await PublishAsync(_activity.Current, timeout.Token).ConfigureAwait(false);
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task PublishAsync(WorkerActivitySnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            await _store.UpsertAsync(
                new IngestionWorkerHeartbeat
                {
                    WorkerId = _workerId,
                    Role = _options.Role.ToString(),
                    MachineName = Environment.MachineName.Length <= 128 ? Environment.MachineName : Environment.MachineName[..128],
                    ProcessId = Environment.ProcessId,
                    State = snapshot.State,
                    Activity = snapshot.Activity,
                    PollIntervalSeconds = (int)Math.Ceiling(_options.PollInterval.TotalSeconds),
                    StartedUtc = _startedUtc,
                    LastHeartbeatUtc = _time.GetUtcNow(),
                    CycleStartedUtc = snapshot.CycleStartedUtc,
                    LastCycleCompletedUtc = snapshot.LastCycleCompletedUtc,
                    NextCycleUtc = snapshot.NextCycleUtc,
                    LastError = snapshot.LastError,
                    LastErrorUtc = snapshot.LastErrorUtc,
                },
                cancellationToken).ConfigureAwait(false);
            if (_publishFailing)
            {
                _publishFailing = false;
                _logger.LogInformation("Worker heartbeat publishing recovered.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // Log once per outage so an unavailable database or a missing migration does not flood the log.
            if (!_publishFailing)
            {
                _publishFailing = true;
                _logger.LogWarning(ex, "Could not publish the worker heartbeat. Run the worker with --init if the database schema is out of date.");
            }
        }
    }

    private async Task RemoveRetiredWorkersAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _store.DeleteOlderThanAsync(_time.GetUtcNow() - IngestionWorkerHeartbeat.RetainFor, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not remove retired worker heartbeats.");
        }
    }
}
