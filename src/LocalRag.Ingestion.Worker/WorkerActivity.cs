using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Thread-safe, in-memory record of what this worker process is doing right now. The ingestion
/// loop and its steps update it; <see cref="WorkerHeartbeatService"/> publishes it to PostgreSQL
/// so the web UI can show it, including while a long step (for example a full scan) is running.
/// </summary>
public sealed class WorkerActivity
{
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private WorkerActivitySnapshot _snapshot;

    public WorkerActivity(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _snapshot = new WorkerActivitySnapshot(IngestionWorkerState.Starting, "Starting up", null, null, null, null, null);
    }

    public WorkerActivitySnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public void CycleStarted()
    {
        var now = _time.GetUtcNow();
        Update(s => s with
        {
            State = IngestionWorkerState.Working,
            Activity = "Starting an ingestion cycle",
            CycleStartedUtc = now,
            NextCycleUtc = null,
        });
    }

    /// <summary>Describes the current step; ignored unless a cycle is running.</summary>
    public void Report(string activity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activity);
        Update(s => s.State == IngestionWorkerState.Working ? s with { Activity = Truncate(activity, IngestionWorkerHeartbeat.MaxActivityLength) } : s);
    }

    public void CycleCompleted(DateTimeOffset nextCycleUtc)
    {
        var now = _time.GetUtcNow();
        Update(s => s with
        {
            State = IngestionWorkerState.Idle,
            Activity = "Waiting for the next cycle",
            LastCycleCompletedUtc = now,
            NextCycleUtc = nextCycleUtc,
        });
    }

    public void CycleFailed(Exception exception, DateTimeOffset nextCycleUtc)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var now = _time.GetUtcNow();
        Update(s => s with
        {
            State = IngestionWorkerState.Failed,
            Activity = "Last cycle failed; it will retry on the next cycle",
            NextCycleUtc = nextCycleUtc,
            LastError = Summarize(exception),
            LastErrorUtc = now,
        });
    }

    public void Stopped() =>
        Update(s => s with { State = IngestionWorkerState.Stopped, Activity = "Stopped", NextCycleUtc = null });

    // The status is visible on the unauthenticated web UI, so only a short type and message are
    // published; stack traces and inner exceptions stay in the worker log.
    private static string Summarize(Exception exception) =>
        Truncate($"{exception.GetType().Name}: {exception.Message}", IngestionWorkerHeartbeat.MaxErrorLength);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private void Update(Func<WorkerActivitySnapshot, WorkerActivitySnapshot> change)
    {
        lock (_gate)
        {
            _snapshot = change(_snapshot);
        }
    }
}

public sealed record WorkerActivitySnapshot(
    IngestionWorkerState State,
    string Activity,
    DateTimeOffset? CycleStartedUtc,
    DateTimeOffset? LastCycleCompletedUtc,
    DateTimeOffset? NextCycleUtc,
    string? LastError,
    DateTimeOffset? LastErrorUtc);
